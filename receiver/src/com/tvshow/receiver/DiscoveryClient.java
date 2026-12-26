package com.tvshow.receiver;

import android.content.Context;
import android.net.wifi.WifiManager;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.util.Log;

import org.json.JSONObject;

import java.io.IOException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;
import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/** Broadcast discovery of TVShow senders on the local subnet. */
public final class DiscoveryClient {
    private static final String TAG = "TVShow.Discovery";
    public static final int DISCOVERY_PORT = 47801;
    public static final int CONTROL_PORT = 47800;
    private static final long EXPIRE_MS = 4500L;
    private static final byte[] DISCOVERY_KEY = hexBytes(
            "08eb5a5139c8c3e66d0c00f0e7f94be6c67d0efda60120ef11940976269b2e03");
    private static final byte[] DISCOVERY_AAD =
            "TVSHOW-DISC-AESGCM-V1".getBytes(StandardCharsets.US_ASCII);
    private static final byte[] DISCOVERY_MAGIC = {'T', 'V', 'S', '1'};
    private static final int GCM_NONCE_SIZE = 12;
    private static final int GCM_TAG_BITS = 128;

    public static final class Device {
        public final String name;
        public final String host;
        public final int port;
        public final String version;
        public final long lastSeen;

        Device(String name, String host, int port, String version, long lastSeen) {
            this.name = name;
            this.host = host;
            this.port = port;
            this.version = version;
            this.lastSeen = lastSeen;
        }
    }

    public interface Listener {
        void onDevicesChanged(List<Device> devices);
    }

    private final Context appContext;
    private final Listener listener;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final Object lock = new Object();
    private final Object nonceLock = new Object();
    private final LinkedHashSet<String> recentNonces = new LinkedHashSet<>();
    private final SecureRandom secureRandom = new SecureRandom();
    private final LinkedHashMap<String, Device> devices = new LinkedHashMap<>();
    private volatile boolean running;
    private volatile DatagramSocket socket;
    private Thread thread;
    private WifiManager.MulticastLock multicastLock;
    private String lastSignature = "";
    private int generation;

    public DiscoveryClient(Context context, Listener listener) {
        this.appContext = context.getApplicationContext();
        this.listener = listener;
    }

    public void start() {
        stop();
        synchronized (lock) {
            devices.clear();
            lastSignature = "";
        }
        running = true;
        final int myGeneration = ++generation;
        thread = new Thread(() -> runLoop(myGeneration), "TVShow-Discovery");
        thread.start();
    }

    public void stop() {
        running = false;
        generation++;
        DatagramSocket s = socket;
        socket = null;
        if (s != null) s.close();
        Thread t = thread;
        thread = null;
        if (t != null) t.interrupt();
        WifiManager.MulticastLock l = multicastLock;
        multicastLock = null;
        if (l != null) {
            try {
                if (l.isHeld()) l.release();
            } catch (Exception ignored) {
            }
        }
    }

    private void runLoop(int myGeneration) {
        WifiManager wm = (WifiManager) appContext.getSystemService(Context.WIFI_SERVICE);
        if (wm != null) {
            try {
                multicastLock = wm.createMulticastLock("tvshow-discovery");
                multicastLock.setReferenceCounted(false);
                multicastLock.acquire();
            } catch (Exception e) {
                Log.w(TAG, "Multicast lock unavailable", e);
            }
        }

        DatagramSocket s = null;
        try {
            s = new DatagramSocket(null);
            s.setReuseAddress(true);
            s.setBroadcast(true);
            s.setSoTimeout(250);
            s.bind(new java.net.InetSocketAddress(0));
            socket = s;
            if (!running || myGeneration != generation) return;

            final List<InetAddress> targets = broadcastTargets();
            long lastSend = 0L;
            while (running && myGeneration == generation) {
                long now = SystemClock.elapsedRealtime();
                if (now - lastSend >= 1000L) {
                    byte[] request = buildDiscoveryPacket();
                    if (request != null) {
                        for (InetAddress target : targets) {
                            try {
                                s.send(new DatagramPacket(request, request.length, target, DISCOVERY_PORT));
                            } catch (Exception e) {
                                Log.d(TAG, "Discovery send failed to " + target + ": " + e.getMessage());
                            }
                        }
                    }
                    lastSend = now;
                }

                try {
                    byte[] buf = new byte[2048];
                    DatagramPacket packet = new DatagramPacket(buf, buf.length);
                    s.receive(packet);
                    handleReply(packet);
                } catch (SocketTimeoutException ignored) {
                } catch (IOException e) {
                    if (!running) break;
                    Log.d(TAG, "Discovery receive: " + e.getMessage());
                }

                pruneAndNotify();
            }
        } catch (Exception e) {
            if (running) Log.w(TAG, "Discovery failed", e);
        } finally {
            if (s != null) {
                try {
                    s.close();
                } catch (Exception ignored) {
                }
            }
            if (socket == s) socket = null;
            WifiManager.MulticastLock l = multicastLock;
            if (l != null) {
                try {
                    if (l.isHeld()) l.release();
                } catch (Exception ignored) {
                }
            }
        }
    }

    private void handleReply(DatagramPacket packet) {
        try {
            String json = decryptDiscovery(packet.getData(), packet.getOffset(), packet.getLength());
            if (json == null) return;
            json = json.trim();
            JSONObject o = new JSONObject(json);
            if (!"TVSHOW1".equals(o.optString("magic"))) return;
            if (!nonceAccepted(o.optString("nonce", ""))) return;
            String name = o.optString("name", "Windows PC").trim();
            String host = o.optString("host", "").trim();
            int port = o.optInt("port", CONTROL_PORT);
            if (name.isEmpty() || host.isEmpty() || host.length() > 64) return;
            if (port < 1 || port > 65535) port = CONTROL_PORT;
            long now = SystemClock.elapsedRealtime();
            synchronized (lock) {
                devices.put(host, new Device(name, host, port,
                        o.optString("version", ""), now));
            }
        } catch (Exception e) {
            Log.d(TAG, "Ignoring malformed discovery reply: " + e.getMessage());
        }
    }

    private void pruneAndNotify() {
        long now = SystemClock.elapsedRealtime();
        List<Device> snapshot;
        String signature;
        synchronized (lock) {
            Iterator<Device> it = devices.values().iterator();
            while (it.hasNext()) {
                if (now - it.next().lastSeen > EXPIRE_MS) it.remove();
            }
            snapshot = new ArrayList<>(devices.values());
            StringBuilder sb = new StringBuilder();
            for (Device d : snapshot) sb.append(d.host).append('|').append(d.name).append('\n');
            signature = sb.toString();
        }
        if (!signature.equals(lastSignature)) {
            lastSignature = signature;
            main.post(() -> {
                if (running) listener.onDevicesChanged(snapshot);
            });
        }
    }

    private static List<InetAddress> broadcastTargets() {
        Set<InetAddress> result = new LinkedHashSet<>();
        try {
            for (NetworkInterface nif : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!nif.isUp() || nif.isLoopback()) continue;
                for (InterfaceAddress ia : nif.getInterfaceAddresses()) {
                    InetAddress a = ia.getAddress();
                    if (!(a instanceof Inet4Address)) continue;
                    InetAddress broadcast = ia.getBroadcast();
                    if (broadcast != null) result.add(broadcast);
                }
            }
        } catch (Exception e) {
            Log.w(TAG, "Unable to enumerate broadcast addresses", e);
        }
        try {
            result.add(InetAddress.getByName("255.255.255.255"));
        } catch (Exception ignored) {
        }
        return new ArrayList<>(result);
    }

    // ------------------------------------------------------------------
    // Discovery datagram protection: AES-256-GCM, layout
    // "TVS1" | 12-byte nonce | ciphertext | 16-byte tag.
    // ------------------------------------------------------------------

    private byte[] buildDiscoveryPacket() {
        try {
            byte[] nonceBytes = new byte[8];
            secureRandom.nextBytes(nonceBytes);
            String requestNonce = toHex(nonceBytes);
            synchronized (nonceLock) {
                recentNonces.add(requestNonce);
                while (recentNonces.size() > 8) {
                    Iterator<String> it = recentNonces.iterator();
                    it.next();
                    it.remove();
                }
            }
            JSONObject o = new JSONObject();
            o.put("type", "discover");
            o.put("v", 1);
            o.put("nonce", requestNonce);
            return encryptDiscovery(o.toString().getBytes(StandardCharsets.UTF_8));
        } catch (Exception e) {
            Log.w(TAG, "Unable to build encrypted discovery request", e);
            return null;
        }
    }

    private boolean nonceAccepted(String nonce) {
        if (nonce == null || nonce.isEmpty()) return false;
        synchronized (nonceLock) {
            return recentNonces.contains(nonce);
        }
    }

    private byte[] encryptDiscovery(byte[] plain) throws GeneralSecurityException {
        byte[] nonce = new byte[GCM_NONCE_SIZE];
        secureRandom.nextBytes(nonce);
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, new SecretKeySpec(DISCOVERY_KEY, "AES"),
                new GCMParameterSpec(GCM_TAG_BITS, nonce));
        cipher.updateAAD(DISCOVERY_AAD);
        byte[] encrypted = cipher.doFinal(plain);
        byte[] packet = new byte[4 + GCM_NONCE_SIZE + encrypted.length];
        System.arraycopy(DISCOVERY_MAGIC, 0, packet, 0, 4);
        System.arraycopy(nonce, 0, packet, 4, GCM_NONCE_SIZE);
        System.arraycopy(encrypted, 0, packet, 4 + GCM_NONCE_SIZE, encrypted.length);
        return packet;
    }

    private String decryptDiscovery(byte[] data, int offset, int length) {
        if (length < 4 + GCM_NONCE_SIZE + 16) return null;
        for (int i = 0; i < 4; i++) {
            if (data[offset + i] != DISCOVERY_MAGIC[i]) return null;
        }
        try {
            byte[] nonce = Arrays.copyOfRange(data, offset + 4, offset + 4 + GCM_NONCE_SIZE);
            byte[] encrypted = Arrays.copyOfRange(data, offset + 4 + GCM_NONCE_SIZE, offset + length);
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE, new SecretKeySpec(DISCOVERY_KEY, "AES"),
                    new GCMParameterSpec(GCM_TAG_BITS, nonce));
            cipher.updateAAD(DISCOVERY_AAD);
            return new String(cipher.doFinal(encrypted), StandardCharsets.UTF_8);
        } catch (Exception e) {
            return null;
        }
    }

    private static String toHex(byte[] bytes) {
        char[] digits = "0123456789abcdef".toCharArray();
        char[] out = new char[bytes.length * 2];
        for (int i = 0; i < bytes.length; i++) {
            int v = bytes[i] & 0xFF;
            out[i * 2] = digits[v >>> 4];
            out[i * 2 + 1] = digits[v & 0x0F];
        }
        return new String(out);
    }

    private static byte[] hexBytes(String hex) {
        byte[] out = new byte[hex.length() / 2];
        for (int i = 0; i < out.length; i++) {
            out[i] = (byte) Integer.parseInt(hex.substring(i * 2, i * 2 + 2), 16);
        }
        return out;
    }
}
