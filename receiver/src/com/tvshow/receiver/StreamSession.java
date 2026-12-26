package com.tvshow.receiver;

import android.content.Context;
import android.util.Log;
import android.view.Surface;

import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.BufferedReader;
import java.io.BufferedWriter;
import java.io.ByteArrayOutputStream;
import java.io.DataInputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.OutputStreamWriter;
import java.net.ConnectException;
import java.net.InetSocketAddress;
import java.net.NoRouteToHostException;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.net.UnknownHostException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;
import javax.net.ssl.SSLException;

/**
 * Owns the control TCP socket, the binary media TCP socket, the video decoder
 * and the digital-audio player for one casting session.
 */
final class StreamSession {
    private static final String TAG = "TVShow.Session";
    static final int MEDIA_RECORD_VIDEO = 1;
    static final int MEDIA_RECORD_AUDIO = 2;
    static final int MAX_MEDIA_RECORD = 32 * 1024 * 1024;

    interface Listener {
        void onConfigured(StreamSession source, SessionInfo info);
        void onStats(StreamSession source, Stats stats);
        void onFinished(StreamSession source, String message, boolean isError);
    }

    static final class SessionInfo {
        String token;
        String pcName;
        String codec;
        int width;
        int height;
        int fps;
        int bitrate;
        boolean audio;
        int audioRate;
        int audioChannels;
        int audioBits;
        int mediaPort;
        int httpPort;
        boolean scaled;
        String encoder;
        String version;
        long serverTimeUs;
        long helloRecvUs;
        boolean videoFirst;
        boolean allowInput;

        boolean isHevc() {
            return "hevc".equalsIgnoreCase(codec);
        }

        String codecLabel() {
            return isHevc() ? "HEVC" : "H.264";
        }
    }

    static final class Stats {
        double fps;
        double mbps;
        long decodedFrames;
        long droppedFrames;
        boolean audio;
        int width;
        int height;
        double latencyMs;
        String codec;
    }

    private final Context appContext;
    private final String host;
    private final int controlPort;
    private final Listener listener;
    private final DeviceCaps caps;
    private final AtomicBoolean terminated = new AtomicBoolean(false);
    private final AtomicLong bytesReceived = new AtomicLong();
    private final Object surfaceLock = new Object();
    private final Object controlWriteLock = new Object();
    private final java.util.concurrent.ExecutorService inputQueue =
            java.util.concurrent.Executors.newSingleThreadExecutor(r -> {
                Thread t = new Thread(r, "TVShow-InputSender");
                t.setDaemon(true);
                return t;
            });

    private volatile Surface surface;
    private volatile boolean closed;
    private volatile Socket controlSocket;
    private volatile Socket mediaSocket;
    private volatile BufferedReader controlIn;
    private volatile BufferedWriter controlOut;
    private volatile InputStream mediaIn;
    private volatile SessionInfo info;
    private volatile AvClock clock;
    private volatile AudioStreamPlayer audioPlayer;
    private volatile VideoDecoder decoder;
    private volatile long serverMinusLocalUs;
    private Thread connectThread;
    private Thread controlReader;
    private Thread mediaReader;
    private Thread statsThread;

    StreamSession(Context context, String host, int controlPort, Surface surface, Listener listener) {
        this.appContext = context.getApplicationContext();
        this.host = host;
        this.controlPort = controlPort;
        this.surface = surface;
        this.listener = listener;
        this.caps = DeviceCaps.query(context);
    }

    void setSurface(Surface s) {
        surface = s;
        synchronized (surfaceLock) {
            surfaceLock.notifyAll();
        }
    }

    void start() {
        connectThread = new Thread(this::connect, "TVShow-Connect");
        connectThread.start();
    }

    private void connect() {
        try {
            if (closed) return;
            Socket ctl = Tls.connect(appContext, host, controlPort, 5000, 7000);
            controlSocket = ctl;
            if (closed) {
                closeQuietly(ctl);
                return;
            }
            ctl.setTcpNoDelay(true);
            ctl.setKeepAlive(true);
            ctl.setSoTimeout(7000);

            BufferedReader cr = new BufferedReader(new java.io.InputStreamReader(
                    ctl.getInputStream(), StandardCharsets.UTF_8));
            BufferedWriter cw = new BufferedWriter(new java.io.OutputStreamWriter(
                    ctl.getOutputStream(), StandardCharsets.UTF_8));

            long helloStartUs = System.currentTimeMillis() * 1000L;
            writeLine(cw, caps.helloJson(controlPort).toString());
            String line = cr.readLine();
            long helloEndUs = System.currentTimeMillis() * 1000L;
            if (line == null) throw new IOException("发射端未响应握手");
            JSONObject response = new JSONObject(line);
            String type = response.optString("type");
            if ("error".equals(type)) {
                throw new IOException(response.optString("message", "发射端暂时无法接受投屏"));
            }
            if (!"session".equals(type)) throw new IOException("握手响应格式无效");
            SessionInfo si = parseInfo(response);
            this.info = si;
            // Estimate the sender-minus-local clock offset from the four
            // handshake timestamps. Using helloRecvUs/serverTimeUs (rather than
            // the client round-trip midpoint) cancels server-side processing
            // time such as creating a virtual display; that processing could
            // otherwise inflate the latency reading by hundreds of ms.
            if (si.serverTimeUs > 0) {
                long localMidUs = helloStartUs + (helloEndUs - helloStartUs) / 2;
                serverMinusLocalUs = si.serverTimeUs - localMidUs;
                if (si.helloRecvUs > 0) {
                    serverMinusLocalUs = (si.helloRecvUs + si.serverTimeUs
                            - helloStartUs - helloEndUs) / 2;
                }
            }

            Socket media = Tls.connect(appContext, host, si.mediaPort, 5000, 6000);
            mediaSocket = media;
            if (closed) {
                closeQuietly(media);
                return;
            }
            media.setTcpNoDelay(true);
            media.setKeepAlive(true);
            media.setSoTimeout(6000);
            OutputStream mo = media.getOutputStream();
            mo.write(("TVSHOW_MEDIA " + si.token + "\n").getBytes(StandardCharsets.US_ASCII));
            mo.flush();
            String ack = readLineRaw(media.getInputStream(), 128);
            if (!"TVSHOW_OK".equals(ack)) throw new IOException("媒体通道握手被拒绝");
            media.setSoTimeout(0);
            ctl.setSoTimeout(0);
            mediaIn = media.getInputStream();
            Log.i(TAG, "TLS media channel ready");

            Surface s = awaitSurface(3500L);
            if (s == null || !s.isValid()) throw new IOException("电视画面组件尚未就绪");
            if (closed) return;
            Log.i(TAG, "Surface ready for decoder");

            controlIn = cr;
            controlOut = cw;
            if (si.audio) {
                clock = new AvClock();
                audioPlayer = new AudioStreamPlayer(appContext, clock, this::fail);
                audioPlayer.start();
            }
            decoder = new VideoDecoder(s, si.isHevc(), si.width, si.height, si.fps, clock,
                    this::fail, serverMinusLocalUs, si.videoFirst);
            decoder.start();

            Log.i(TAG, "Session configured: pc=" + si.pcName + " codec=" + si.codec
                    + " " + si.width + "x" + si.height + "@" + si.fps
                    + " bitrate=" + si.bitrate + " audio=" + si.audio
                    + " scaled=" + si.scaled + " encoder=" + si.encoder);
            listener.onConfigured(this, si);

            controlReader = new Thread(this::controlReadLoop, "TVShow-ControlReader");
            mediaReader = new Thread(this::mediaReaderLoop, "TVShow-MediaReader");
            statsThread = new Thread(this::statsLoop, "TVShow-Stats");
            controlReader.start();
            mediaReader.start();
            statsThread.start();
        } catch (Throwable t) {
            if (!closed) {
                Log.e(TAG, "Session connect failed", t);
                fail(describeConnectFailure(t));
            }
        }
    }

    private static SessionInfo parseInfo(JSONObject o) throws IOException {
        SessionInfo si = new SessionInfo();
        si.token = o.optString("token", "");
        si.pcName = o.optString("pcName", "Windows PC");
        si.codec = o.optString("codec", "h264");
        si.width = o.optInt("width", 0);
        si.height = o.optInt("height", 0);
        si.fps = o.optInt("fps", 0);
        si.bitrate = o.optInt("bitrate", 0);
        si.audio = o.optBoolean("audio", true);
        si.audioRate = o.optInt("audioRate", 48000);
        si.audioChannels = o.optInt("audioChannels", 2);
        si.audioBits = o.optInt("audioBits", 16);
        si.mediaPort = o.optInt("mediaPort", 47801);
        si.httpPort = o.optInt("httpPort", 47890);
        si.scaled = o.optBoolean("scaled", false);
        si.encoder = o.optString("encoder", "");
        si.version = o.optString("version", "");
        si.serverTimeUs = o.optLong("serverTimeUs", 0L);
        si.helloRecvUs = o.optLong("helloRecvUs", 0L);
        si.videoFirst = o.optBoolean("videoFirst", false);
        si.allowInput = o.optBoolean("allowInput", false);
        if (si.token.isEmpty() || si.width < 16 || si.width > 4096
                || si.height < 16 || si.height > 4096 || si.fps < 1 || si.fps > 120
                || si.mediaPort < 1 || si.mediaPort > 65535
                || si.httpPort < 1 || si.httpPort > 65535) {
            throw new IOException("发射端下发的会话参数无效");
        }
        if (!"hevc".equalsIgnoreCase(si.codec) && !"h264".equalsIgnoreCase(si.codec)) {
            throw new IOException("不支持的视频编码：" + si.codec);
        }
        return si;
    }

    private Surface awaitSurface(long timeoutMs) throws InterruptedException {
        long deadline = System.nanoTime() + timeoutMs * 1_000_000L;
        synchronized (surfaceLock) {
            while (surface == null || !surface.isValid()) {
                long remaining = deadline - System.nanoTime();
                if (remaining <= 0) return null;
                surfaceLock.wait(Math.max(1L, Math.min(100L, remaining / 1_000_000L)));
            }
            return surface;
        }
    }

    private void mediaReaderLoop() {
        final InputStream in = mediaIn;
        if (in == null) return;
        try (DataInputStream din = new DataInputStream(new BufferedInputStream(in, 64 * 1024))) {
            byte[] header = new byte[24];
            while (!closed) {
                int bodyLength;
                try {
                    bodyLength = din.readInt();
                } catch (EOFException eof) {
                    break;
                }
                if (bodyLength < 24 || bodyLength > MAX_MEDIA_RECORD) {
                    throw new IOException("媒体记录长度异常：" + bodyLength);
                }
                din.readFully(header);
                int payloadLength = bodyLength - 24;
                byte[] payload = new byte[payloadLength];
                if (payloadLength > 0) din.readFully(payload);
                bytesReceived.addAndGet(4L + bodyLength);
                if (closed) break;

                int type = header[0] & 0xFF;
                int flags = header[1] & 0xFF;
                ByteBuffer h = ByteBuffer.wrap(header).order(ByteOrder.BIG_ENDIAN);
                int frameId = h.getInt(4);
                long ptsUs = h.getLong(8);
                long senderTimeUs = h.getLong(16);

                if (type == MEDIA_RECORD_VIDEO) {
                    VideoDecoder d = decoder;
                    if (d != null) d.submitFrame(frameId, ptsUs, payload, (flags & 1) != 0, senderTimeUs);
                } else if (type == MEDIA_RECORD_AUDIO) {
                    AudioStreamPlayer a = audioPlayer;
                    if (a != null) a.enqueue(frameId, ptsUs, payload);
                }
            }
            if (!closed) finish(false, "电脑端已结束投屏", false);
        } catch (Throwable t) {
            if (!closed) finish(true, "媒体连接中断：" + shortMessage(t), true);
        }
    }

    private void controlReadLoop() {
        final BufferedReader reader = controlIn;
        if (reader == null) return;
        try {
            String line;
            while (!closed && (line = reader.readLine()) != null) {
                if (line.trim().isEmpty()) continue;
                try {
                    JSONObject o = new JSONObject(line);
                    String type = o.optString("type");
                    if ("error".equals(type) || "stop".equals(type)) {
                        finish(false, o.optString("message", "电脑端已停止共享"), "error".equals(type));
                    }
                } catch (Exception ignored) {
                }
            }
            if (!closed) finish(false, "电脑端已结束投屏", false);
        } catch (Throwable t) {
            if (!closed) finish(false, "电脑端已断开连接", false);
        }
    }

    private void statsLoop() {
        long lastBytes = bytesReceived.get();
        long lastDecoded = 0L;
        long lastNs = System.nanoTime();
        int lowFpsStreak = 0;
        while (!closed) {
            try {
                Thread.sleep(1000L);
            } catch (InterruptedException e) {
                break;
            }
            if (closed) break;
            long now = System.nanoTime();
            double seconds = Math.max(0.1, (now - lastNs) / 1_000_000_000.0);
            long bytes = bytesReceived.get();
            VideoDecoder d = decoder;
            long decoded = d == null ? 0L : d.getDecodedFrames();
            long dropped = d == null ? 0L : d.getDroppedFrames();
            SessionInfo si = info;

            Stats st = new Stats();
            st.fps = (decoded - lastDecoded) / seconds;
            st.mbps = (bytes - lastBytes) * 8.0 / seconds / 1_000_000.0;
            st.decodedFrames = decoded;
            st.droppedFrames = dropped;
            st.audio = audioPlayer != null && audioPlayer.isPlaying();
            st.width = si == null ? 0 : si.width;
            st.height = si == null ? 0 : si.height;
            st.latencyMs = d == null ? -1.0 : d.getLatencyMs();
            st.codec = si == null ? "" : si.codecLabel();
            if (st.fps < 30.0 && st.decodedFrames > 20) {
                lowFpsStreak++;
                if (lowFpsStreak >= 2) {
                    lowFpsStreak = 0;
                    dumpPipelineThreads(st);
                }
            } else {
                lowFpsStreak = 0;
            }
            lastBytes = bytes;
            lastDecoded = decoded;
            lastNs = now;

            listener.onStats(this, st);
            Log.i(TAG, "Stats: " + formatStats(st));
            try {
                JSONObject payload = new JSONObject();
                payload.put("type", "stats");
                payload.put("fps", Math.round(st.fps * 10.0) / 10.0);
                payload.put("mbps", Math.round(st.mbps * 10.0) / 10.0);
                payload.put("decoded", st.decodedFrames);
                payload.put("dropped", st.droppedFrames);
                payload.put("audio", st.audio);
                payload.put("width", st.width);
                payload.put("height", st.height);
                payload.put("codec", st.codec);
                payload.put("latencyMs", st.latencyMs > 0
                        ? Math.round(st.latencyMs * 10.0) / 10.0 : 0.0);
                sendControl(payload.toString());
            } catch (Throwable t) {
                if (!closed) finish(false, "电脑端已断开连接", false);
                break;
            }
        }
    }

    private void dumpPipelineThreads(Stats st) {
        try {
            Log.w(TAG, "Low-FPS pipeline diagnostic: fps=" + String.format(Locale.US, "%.1f", st.fps)
                    + " dropped=" + st.droppedFrames + " decoded=" + st.decodedFrames);
            for (Map.Entry<Thread, StackTraceElement[]> e : Thread.getAllStackTraces().entrySet()) {
                Thread t = e.getKey();
                if (!t.getName().startsWith("TVShow-")) continue;
                Log.w(TAG, "Thread " + t.getName() + " state=" + t.getState());
                StackTraceElement[] trace = e.getValue();
                for (int i = 0; i < Math.min(trace.length, 12); i++) {
                    Log.w(TAG, "    at " + trace[i]);
                }
            }
        } catch (Exception ex) {
            Log.w(TAG, "Thread dump failed", ex);
        }
    }

    private void sendControl(String json) throws IOException {
        synchronized (controlWriteLock) {
            BufferedWriter out = controlOut;
            if (out == null) throw new IOException("控制通道未就绪");
            out.write(json);
            out.write('\n');
            out.flush();
        }
    }

    void sendInputRaw(String json) {
        if (closed) return;
        inputQueue.execute(() -> {
            if (closed) return;
            try {
                sendControl(json);
            } catch (Throwable t) {
                if (!closed) Log.w(TAG, "Remote input send failed: " + t);
            }
        });
    }

    private void fail(String message) {
        Log.e(TAG, "Session failed: " + message);
        finish(true, message, true);
    }

    private void finish(boolean isError, String message, boolean notifyListener) {
        if (!terminated.compareAndSet(false, true)) return;
        closed = true;
        cleanup();
        if (notifyListener) {
            try {
                listener.onFinished(this, message, isError);
            } catch (Exception ignored) {
            }
        }
    }

    /** User-initiated close: releases resources and suppresses callbacks. */
    void close() {
        if (!terminated.compareAndSet(false, true)) return;
        closed = true;
        cleanup();
    }

    private void cleanup() {
        closeQuietly(controlSocket);
        closeQuietly(mediaSocket);
        VideoDecoder d = decoder;
        if (d != null) d.stop();
        AudioStreamPlayer a = audioPlayer;
        if (a != null) a.stop();
        if (connectThread != null) connectThread.interrupt();
        if (controlReader != null) controlReader.interrupt();
        if (mediaReader != null) mediaReader.interrupt();
        if (statsThread != null) statsThread.interrupt();
        inputQueue.shutdownNow();
    }

    private static void closeQuietly(Socket s) {
        if (s == null) return;
        try {
            s.close();
        } catch (Exception ignored) {
        }
    }

    private static void writeLine(BufferedWriter out, String line) throws IOException {
        out.write(line);
        out.write('\n');
        out.flush();
    }

    /** Reads a single ASCII line without over-reading into the binary media stream. */
    static String readLineRaw(InputStream in, int maxLength) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream(32);
        while (out.size() < maxLength) {
            int b = in.read();
            if (b < 0) {
                return out.size() == 0 ? null : out.toString("US-ASCII");
            }
            if (b == '\n') break;
            if (b != '\r') out.write(b);
        }
        return out.toString("US-ASCII");
    }

    private static String describeConnectFailure(Throwable t) {
        if (t instanceof UnknownHostException) return "找不到电脑地址";
        if (t instanceof SocketTimeoutException) return "连接超时，请检查电脑 IP 和同一 Wi-Fi";
        if (t instanceof ConnectException) return "连接被拒绝，请确认电脑端 TVShow 正在共享";
        if (t instanceof NoRouteToHostException) return "无法到达电脑，请检查局域网连接";
        if (t instanceof SSLException) return "加密握手失败，请确认电视端与电脑端 TVShow 版本一致";
        String m = t.getMessage();
        return m == null || m.trim().isEmpty() ? "连接失败" : m;
    }

    private static String shortMessage(Throwable t) {
        String m = t.getMessage();
        return m == null || m.trim().isEmpty() ? t.getClass().getSimpleName() : m;
    }

    static String formatStats(Stats st) {
        String latency = st.latencyMs > 0 ? String.format(Locale.US, "%.0f ms", st.latencyMs) : "—";
        return String.format(Locale.US, "%.1f FPS · %.1f Mbps · 丢帧 %d · 音频%s · 延迟 %s",
                st.fps, st.mbps, st.droppedFrames, st.audio ? "已开启" : "未开启", latency);
    }
}
