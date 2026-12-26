package com.tvshow.receiver;

import android.app.Activity;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;

import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.Arrays;
import java.util.Locale;

/**
 * OTA helper: fetches /version.json and the APK from the sender's pinned-TLS
 * HTTPS server, verifies SHA-256, and installs through Android's
 * PackageInstaller. The system confirmation dialog is handled by
 * InstallResultReceiver.
 */
final class UpdateClient {
    private static final String TAG = "TVShow.Update";
    static final int DEFAULT_HTTP_PORT = 47890;
    private static final int MAX_JSON_BYTES = 256 * 1024;
    private static final int MAX_APK_BYTES = 64 * 1024 * 1024;

    interface CheckCallback {
        void onResult(UpdateInfo info, String error);
    }

    static final class UpdateInfo {
        int versionCode;
        String versionName = "";
        long size;
        String sha256 = "";
        String apk = "/tvshow-receiver.apk";
    }

    private UpdateClient() {
    }

    static int installedVersionCode(Context context) {
        try {
            PackageInfo pi = context.getPackageManager()
                    .getPackageInfo(context.getPackageName(), 0);
            return Build.VERSION.SDK_INT >= 28 ? (int) pi.getLongVersionCode() : pi.versionCode;
        } catch (Exception e) {
            return 0;
        }
    }

    static String installedVersionName(Context context) {
        try {
            return context.getPackageManager().getPackageInfo(context.getPackageName(), 0).versionName;
        } catch (Exception e) {
            return "?";
        }
    }

    static void checkAsync(Context context, String host, int port, CheckCallback callback) {
        Context app = context.getApplicationContext();
        Handler main = new Handler(Looper.getMainLooper());
        new Thread(() -> {
            UpdateInfo info = null;
            String error = null;
            try {
                info = fetchInfo(app, host, port);
            } catch (Throwable t) {
                error = t.getMessage() == null ? t.toString() : t.getMessage();
            }
            final UpdateInfo result = info;
            final String err = error;
            main.post(() -> callback.onResult(result, err));
        }, "TVShow-UpdateCheck").start();
    }

    static UpdateInfo fetchInfo(Context context, String host, int port) throws Exception {
        byte[] body = httpGet(context, host, port, "/version.json", MAX_JSON_BYTES);
        JSONObject o = new JSONObject(new String(body, StandardCharsets.UTF_8));
        UpdateInfo info = new UpdateInfo();
        info.versionCode = o.optInt("versionCode", 0);
        info.versionName = o.optString("versionName", "");
        info.size = o.optLong("size", 0);
        info.sha256 = o.optString("sha256", "");
        info.apk = o.optString("apk", "/tvshow-receiver.apk");
        if (info.versionCode <= 0 || info.sha256.length() != 64
                || !info.apk.startsWith("/")) {
            throw new IOException("更新信息无效");
        }
        return info;
    }

    static File download(Context context, String host, int port, UpdateInfo info) throws Exception {
        byte[] data = httpGet(context, host, port, info.apk, MAX_APK_BYTES);
        if (info.size > 0 && data.length != info.size) {
            throw new IOException("APK 大小不匹配：" + data.length + " != " + info.size);
        }
        String actual = sha256Hex(data);
        if (!actual.equalsIgnoreCase(info.sha256)) {
            throw new IOException("APK SHA-256 校验失败");
        }
        File output = new File(context.getCacheDir(), "tvshow-update.apk");
        try (FileOutputStream out = new FileOutputStream(output)) {
            out.write(data);
            out.getFD().sync();
        }
        Log.i(TAG, "OTA APK downloaded and verified: " + data.length + " bytes " + actual);
        return output;
    }

    static void installApk(Activity activity, File apk) throws Exception {
        PackageInstaller installer = activity.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams params = new PackageInstaller.SessionParams(
                PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        params.setSize(apk.length());
        int sessionId = installer.createSession(params);
        try (PackageInstaller.Session session = installer.openSession(sessionId);
             FileInputStream input = new FileInputStream(apk)) {
            byte[] buffer = new byte[64 * 1024];
            int n;
            long offset = 0;
            while ((n = input.read(buffer)) > 0) {
                try (OutputStream out = session.openWrite("tvshow.apk", offset, n)) {
                    out.write(buffer, 0, n);
                    out.flush();
                    session.fsync(out);
                }
                offset += n;
            }
        } catch (Throwable t) {
            try {
                installer.abandonSession(sessionId);
            } catch (Throwable ignored) {
            }
            throw t instanceof Exception ? (Exception) t : new IOException(t.getMessage());
        }
        Intent receiver = new Intent(activity, InstallResultReceiver.class);
        receiver.setAction(InstallResultReceiver.ACTION_INSTALL_RESULT);
        int flags = PendingIntent.FLAG_UPDATE_CURRENT;
        if (Build.VERSION.SDK_INT >= 31) flags |= PendingIntent.FLAG_MUTABLE;
        PendingIntent pending = PendingIntent.getBroadcast(activity, sessionId, receiver, flags);
        try (PackageInstaller.Session session = installer.openSession(sessionId)) {
            session.commit(pending.getIntentSender());
        }
        Log.i(TAG, "PackageInstaller session committed: " + sessionId);
    }

    /**
     * MIUI/HyperOS rejects in-app self-update sessions with
     * INSTALL_FAILED_ABORTED: User rejected permissions. Hand the already
     * verified APK to the normal system installer instead; it shows its own
     * confirmation UI. The app has to allow "install unknown apps" once.
     */
    static boolean launchSystemInstaller(Context context, File apk) {
        if (apk == null || !apk.isFile()) return false;
        Uri uri = new Uri.Builder().scheme("content")
                .authority(UpdateFileProvider.AUTHORITY)
                .appendPath(UpdateFileProvider.APK_NAME).build();
        Intent intent = new Intent(Intent.ACTION_VIEW);
        intent.setDataAndType(uri, "application/vnd.android.package-archive");
        intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
        try {
            context.startActivity(intent);
            Log.i(TAG, "Falling back to system installer via content URI");
            return true;
        } catch (Throwable t) {
            Log.e(TAG, "Cannot open system installer", t);
            return false;
        }
    }

    private static byte[] httpGet(Context context, String host, int port, String path, int maxBytes)
            throws Exception {
        Socket socket = Tls.connect(context, host, port, 5000, 7000);
        try {
            socket.setSoTimeout(15000);
            OutputStream out = socket.getOutputStream();
            String request = "GET " + path + " HTTP/1.1\r\nHost: " + host + ":" + port
                    + "\r\nConnection: close\r\n\r\n";
            out.write(request.getBytes(StandardCharsets.US_ASCII));
            out.flush();
            ByteArrayOutputStream buffer = new ByteArrayOutputStream();
            InputStream in = socket.getInputStream();
            byte[] chunk = new byte[16384];
            int n;
            while ((n = in.read(chunk)) > 0) {
                buffer.write(chunk, 0, n);
                if (buffer.size() > maxBytes + 65536) throw new IOException("响应过大");
            }
            byte[] all = buffer.toByteArray();
            int split = indexOfHeaders(all);
            if (split < 0) throw new IOException("HTTP 响应格式无效");
            String headers = new String(all, 0, split, StandardCharsets.ISO_8859_1);
            String first = headers.split("\r\n", 2)[0];
            if (!first.contains(" 200 ")) throw new IOException("服务器返回 " + first);
            int bodyLength = all.length - split - 4;
            if (bodyLength < 0 || bodyLength > maxBytes) throw new IOException("响应大小异常");
            return Arrays.copyOfRange(all, split + 4, all.length);
        } finally {
            try {
                socket.close();
            } catch (Exception ignored) {
            }
        }
    }

    private static int indexOfHeaders(byte[] data) {
        for (int i = 0; i + 3 < data.length; i++) {
            if (data[i] == '\r' && data[i + 1] == '\n'
                    && data[i + 2] == '\r' && data[i + 3] == '\n') return i;
        }
        return -1;
    }

    private static String sha256Hex(byte[] data) throws Exception {
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        byte[] digest = md.digest(data);
        StringBuilder sb = new StringBuilder(digest.length * 2);
        for (byte b : digest) sb.append(String.format(Locale.US, "%02x", b & 0xFF));
        return sb.toString();
    }
}
