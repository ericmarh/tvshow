package com.tvshow.receiver;

import android.media.MediaCodec;
import android.media.MediaCodecList;
import android.media.MediaFormat;
import android.os.Build;
import android.os.SystemClock;
import android.util.Log;
import android.view.Surface;

import java.io.IOException;
import java.nio.ByteBuffer;
import java.util.Arrays;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;

/**
 * Direct MediaCodec H.264/HEVC decoder rendering to the receiver's SurfaceView.
 * Incoming frames are already in presentation order (no B-frames). If the
 * decoder cannot keep up, the queue is flushed and decoding resumes at the next
 * random-access frame instead of accumulating latency.
 */
final class VideoDecoder {
    private static final String TAG = "TVShow.Video";
    private static final int MAX_QUEUED_FRAMES = 48;
    // Low-latency mode: start decoding a frame about 28 ms before its audio-clock
    // presentation time. The previous 90 ms lead was the largest fixed buffer
    // in the receive path.
    private static final long PREDECODE_LEAD_US = 12_000L;
    private static final long JOIN_MIN_PTS_US = 500_000L;
    private static final long JOIN_FALLBACK_MS = 3500L;
    static final int BUFFER_FLAG_KEY_FRAME = 1;

    interface ErrorListener {
        void onDecoderError(String message);
    }

    private static final class Frame {
        final int id;
        final long ptsUs;
        final byte[] data;
        final boolean key;
        final long sendTimeUs;

        Frame(int id, long ptsUs, byte[] data, boolean key, long sendTimeUs) {
            this.id = id;
            this.ptsUs = ptsUs;
            this.data = data;
            this.key = key;
            this.sendTimeUs = sendTimeUs;
        }
    }

    private final Surface surface;
    private final boolean hevc;
    private final String mime;
    private final int width;
    private final int height;
    private final int fps;
    private final AvClock clock;
    private final ErrorListener errorListener;
    private final long serverMinusLocalUs;
    private final boolean videoFirst;
    private final ConcurrentHashMap<Long, Long> sendTimes = new ConcurrentHashMap<>();
    private final ConcurrentHashMap<Long, Long> receiveTimes = new ConcurrentHashMap<>();
    private final ArrayBlockingQueue<Frame> queue = new ArrayBlockingQueue<>(MAX_QUEUED_FRAMES);
    private final AtomicBoolean closed = new AtomicBoolean(false);
    private final AtomicLong dropped = new AtomicLong();
    private final AtomicLong decoded = new AtomicLong();
    private volatile boolean waitingForKey = true;
    private volatile double latencyMs = -1.0;
    private volatile long joinPtsUs = -1L;
    private final long createdRealtimeMs = SystemClock.elapsedRealtime();
    private MediaCodec codec;
    private byte[] lastConfig;
    private Thread inputThread;
    private Thread outputThread;

    VideoDecoder(Surface surface, boolean hevc, int width, int height, int fps,
                 AvClock clock, ErrorListener errorListener, long serverMinusLocalUs,
                 boolean videoFirst) {
        this.surface = surface;
        this.hevc = hevc;
        this.mime = hevc ? MediaFormat.MIMETYPE_VIDEO_HEVC : MediaFormat.MIMETYPE_VIDEO_AVC;
        this.width = width;
        this.height = height;
        this.fps = fps;
        this.clock = clock;
        this.errorListener = errorListener;
        this.serverMinusLocalUs = serverMinusLocalUs;
        this.videoFirst = videoFirst;
    }

    void start() {
        inputThread = new Thread(this::inputLoop, "TVShow-VideoIn");
        inputThread.start();
    }

    long getDecodedFrames() {
        return decoded.get();
    }

    long getDroppedFrames() {
        return dropped.get();
    }

    double getLatencyMs() {
        return latencyMs;
    }

    boolean isConfigured() {
        return codec != null;
    }

    void submitFrame(int frameId, long ptsUs, byte[] data, boolean key, long sendTimeUs) {
        if (closed.get() || data == null || data.length == 0) return;
        synchronized (queue) {
            if (waitingForKey && !key) {
                dropped.incrementAndGet();
                return;
            }
            if (queue.size() >= MAX_QUEUED_FRAMES) {
                dropped.addAndGet(queue.size());
                queue.clear();
                waitingForKey = true;
            }
            if (waitingForKey) {
                if (!key) {
                    dropped.incrementAndGet();
                    return;
                }
                waitingForKey = false;
            }
            if (queue.offer(new Frame(frameId, ptsUs, data, key, sendTimeUs))) {
                if (sendTimeUs > 0) {
                    sendTimes.put(ptsUs, sendTimeUs);
                    receiveTimes.put(ptsUs, System.nanoTime());
                    if (sendTimes.size() > 512) sendTimes.clear();
                    if (receiveTimes.size() > 512) receiveTimes.clear();
                }
            } else {
                dropped.incrementAndGet();
                waitingForKey = true;
            }
        }
    }

    private void inputLoop() {
        int preClockFrames = 0;
        while (!closed.get()) {
            Frame frame;
            try {
                frame = queue.poll(100, TimeUnit.MILLISECONDS);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                break;
            }
            if (frame == null) continue;

            // Warm up the decoder on the first GOP, then join live at the next
            // keyframe. Frames before the join point are decoded/display-discarded
            // so codec setup time is not carried as permanent playback delay.
            if (clock != null && joinPtsUs < 0 && frame.key &&
                    (frame.ptsUs >= JOIN_MIN_PTS_US ||
                            SystemClock.elapsedRealtime() - createdRealtimeMs >= JOIN_FALLBACK_MS)) {
                joinPtsUs = frame.ptsUs;
                clock.setJoinPtsUs(joinPtsUs);
                clock.markVideoReady();
                Log.i(TAG, "Live join at keyframe ptsMs=" + (joinPtsUs / 1000));
            }

            // After the join point, feed the decoder only shortly before a frame
            // is due on the audio master clock. Without this gate, a network/TLS
            // burst could pin every decoder buffer in SurfaceFlinger.
            if (clock != null && !videoFirst && joinPtsUs >= 0 && !closed.get()) {
                try {
                    if (!clock.isStarted()) {
                        if (preClockFrames >= 4) {
                            while (!closed.get() && !clock.isStarted()) Thread.sleep(2);
                        }
                        if (!clock.isStarted() && !closed.get()) preClockFrames++;
                    }
                    if (clock.isStarted()) {
                        while (!closed.get() &&
                                frame.ptsUs > clock.currentAudioPtsUs() + PREDECODE_LEAD_US) {
                            Thread.sleep(1);
                        }
                    }
                } catch (InterruptedException ie) {
                    Thread.currentThread().interrupt();
                    break;
                }
            }
            if (closed.get()) break;

            if (frame.id % 60 == 0) {
                Long recvNs = receiveTimes.get(frame.ptsUs);
                long audioNowMs = clock == null ? -1 : clock.currentAudioPtsUs() / 1000L;
                double waitedMs = recvNs == null ? -1 : (System.nanoTime() - recvNs) / 1_000_000.0;
                Log.i(TAG, "Feed id=" + frame.id + " ptsMs=" + (frame.ptsUs / 1000)
                        + " audioNowMs=" + audioNowMs + " waitedMs="
                        + String.format(java.util.Locale.US, "%.1f", waitedMs));
            }

            final AnnexB.Processed processed = AnnexB.process(frame.data, hevc);
            try {
                if (codec == null) {
                    if (!frame.key || !processed.hasConfig) {
                        dropped.incrementAndGet();
                        continue;
                    }
                    configure(processed);
                    lastConfig = processed.combinedConfig;
                    outputThread = new Thread(this::outputLoop, "TVShow-VideoOut");
                    outputThread.start();
                    Log.i(TAG, "Decoder configured: " + mime + " " + width + "x" + height
                            + "@" + fps + " codec=" + codec.getName());
                } else if (processed.hasConfig && !Arrays.equals(lastConfig, processed.combinedConfig)) {
                    queueCodecBuffer(processed.combinedConfig);
                    lastConfig = processed.combinedConfig;
                }

                if (processed.payload.length == 0) continue;
                int flags = frame.key ? MediaCodec.BUFFER_FLAG_KEY_FRAME : 0;
                if (!queueFrame(processed.payload, frame.ptsUs, flags)) {
                    dropped.incrementAndGet();
                    synchronized (queue) {
                        waitingForKey = true;
                    }
                }
            } catch (Throwable t) {
                if (!closed.get()) {
                    Log.e(TAG, "Video input failed", t);
                    fail("视频解码失败：" + t.getMessage());
                }
                return;
            }
        }
    }

    private void configure(AnnexB.Processed p) throws IOException {
        MediaFormat format = MediaFormat.createVideoFormat(mime, width, height);
        format.setInteger(MediaFormat.KEY_FRAME_RATE, fps);
        format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, Math.max(2 * 1024 * 1024,
                (int) Math.min(Integer.MAX_VALUE, (long) width * height)));
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1);
        }
        if (hevc) {
            format.setByteBuffer("csd-0", ByteBuffer.wrap(p.hevcConfig));
        } else {
            format.setByteBuffer("csd-0", ByteBuffer.wrap(p.sps));
            format.setByteBuffer("csd-1", ByteBuffer.wrap(p.pps));
        }

        String codecName = null;
        try {
            codecName = new MediaCodecList(MediaCodecList.REGULAR_CODECS)
                    .findDecoderForFormat(format);
        } catch (Exception e) {
            Log.w(TAG, "findDecoderForFormat failed, using default decoder for " + mime, e);
        }
        MediaCodec created = codecName != null
                ? MediaCodec.createByCodecName(codecName)
                : MediaCodec.createDecoderByType(mime);
        created.configure(format, surface, null, 0);
        created.start();
        codec = created;
    }

    private boolean queueFrame(byte[] data, long ptsUs, int flags) {
        MediaCodec c = codec;
        if (c == null) return false;
        // Briefly wait for a decoder input buffer. At startup SurfaceFlinger may hold
        // all output buffers until the audio master clock begins; 15 ms was too short
        // and caused a needless wait for the next IDR a full second later.
        int inputIndex = c.dequeueInputBuffer(250_000);
        if (inputIndex < 0) {
            Log.w(TAG, "No decoder input buffer available; waiting for next keyframe");
            return false;
        }
        ByteBuffer input = c.getInputBuffer(inputIndex);
        if (input == null) return false;
        input.clear();
        if (input.capacity() < data.length) {
            throw new IllegalStateException("解码输入缓冲区不足: " + input.capacity() + " < " + data.length);
        }
        input.put(data);
        c.queueInputBuffer(inputIndex, 0, data.length, ptsUs, flags);
        return true;
    }

    private void queueCodecBuffer(byte[] data) {
        if (data == null || data.length == 0) return;
        MediaCodec c = codec;
        if (c == null) return;
        int inputIndex = c.dequeueInputBuffer(20_000);
        if (inputIndex < 0) return;
        ByteBuffer input = c.getInputBuffer(inputIndex);
        if (input == null) return;
        input.clear();
        if (input.capacity() < data.length) return;
        input.put(data);
        c.queueInputBuffer(inputIndex, 0, data.length, 0, MediaCodec.BUFFER_FLAG_CODEC_CONFIG);
    }

    private void outputLoop() {
        MediaCodec c = codec;
        if (c == null) return;
        MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
        boolean firstFrame = true;
        int outputCount = 0;
        while (!closed.get()) {
            try {
                int outIndex = c.dequeueOutputBuffer(info, 10_000);
                if (outIndex == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                    Log.i(TAG, "Decoder output format: " + c.getOutputFormat());
                    continue;
                }
                if (outIndex < 0) continue;
                if ((info.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) {
                    c.releaseOutputBuffer(outIndex, false);
                    continue;
                }
                if (clock != null) {
                    long joinPts = joinPtsUs;
                    if (joinPts < 0 || info.presentationTimeUs < joinPts) {
                        sendTimes.remove(info.presentationTimeUs);
                        c.releaseOutputBuffer(outIndex, false);
                        continue;
                    }
                }

                if (firstFrame) {
                    firstFrame = false;
                    if (clock != null) clock.markVideoReady();
                }

                if (clock != null && videoFirst) {
                    // Video-first low-latency mode: render immediately on decode
                    // and do not wait for the audio device's (often 100 ms+)
                    // playback latency. Audio starts independently at the join
                    // point, so sound can trail the picture slightly.
                    long now = System.nanoTime();
                    updateLatency(info.presentationTimeUs, now, now);
                    long n = decoded.get();
                    if (n < 3 || n % 120 == 0) {
                        Log.i(TAG, "Render #" + n + " ptsMs=" + (info.presentationTimeUs / 1000)
                                + " videoFirst=true latencyMs="
                                + String.format(java.util.Locale.US, "%.0f", latencyMs));
                    }
                    c.releaseOutputBuffer(outIndex, true);
                    decoded.incrementAndGet();
                    continue;
                }

                if (clock != null) {
                    boolean started = clock.awaitStarted(2500L);
                    if (closed.get()) {
                        c.releaseOutputBuffer(outIndex, false);
                        break;
                    }
                    if (started) {
                        long now = System.nanoTime();
                        long target = clock.renderTimeNsFor(info.presentationTimeUs);
                        // A healthy audio-master schedule is only one or two frames ahead.
                        // A large lead means the clocks have diverged; do not let it pin
                        // all of the decoder's output buffers in SurfaceFlinger.
                        if (target - now > 250_000_000L) target = now;
                        if (target < now) target = now;
                        long n = decoded.get();
                        updateLatency(info.presentationTimeUs, now, target);
                        if (n < 3 || n % 120 == 0) {
                            Long recvNs = receiveTimes.remove(info.presentationTimeUs);
                            double ageMs = recvNs == null ? -1.0 : (now - recvNs) / 1_000_000.0;
                            Log.i(TAG, "Render #" + n + " ptsMs=" + (info.presentationTimeUs / 1000)
                                    + " leadMs=" + ((target - now) / 1000000)
                                    + " latencyMs=" + String.format(java.util.Locale.US, "%.0f", latencyMs)
                                    + " ageAtOutputMs=" + String.format(java.util.Locale.US, "%.1f", ageMs));
                        }
                        if (outputCount % 60 == 0) {
                            Log.i(TAG, "Output ptsMs=" + (info.presentationTimeUs / 1000)
                                    + " wallMs=" + SystemClock.elapsedRealtime());
                        }
                        outputCount++;
                        c.releaseOutputBuffer(outIndex, target);
                    } else {
                        c.releaseOutputBuffer(outIndex, true);
                    }
                } else {
                    c.releaseOutputBuffer(outIndex, true);
                }
                decoded.incrementAndGet();
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                break;
            } catch (IllegalStateException e) {
                if (!closed.get()) {
                    Log.e(TAG, "Video output failed", e);
                    fail("视频显示失败：" + e.getMessage());
                }
                break;
            } catch (Throwable t) {
                if (!closed.get()) {
                    Log.e(TAG, "Video output failed", t);
                    fail("视频显示失败：" + t.getMessage());
                }
                break;
            }
        }
    }

    /**
     * Latency from the sender's pre-send timestamp to the predicted display time
     * (includes sender pacing, TLS/TCP transport, receiver buffers, decode and
     * SurfaceFlinger scheduling; excludes capture/encode and TV panel latency).
     */
    private void updateLatency(long ptsUs, long nowNs, long targetNs) {
        Long sentUs = sendTimes.remove(ptsUs);
        if (sentUs == null || sentUs <= 0) return;
        long leadUs = Math.max(0L, (targetNs - nowNs) / 1000L);
        long localDisplayUs = System.currentTimeMillis() * 1000L + leadUs;
        long senderDisplayUs = localDisplayUs + serverMinusLocalUs;
        long latUs = senderDisplayUs - sentUs;
        if (latUs < -20_000L || latUs > 2_000_000L) return;
        double ms = Math.max(0.0, latUs / 1000.0);
        double old = latencyMs;
        latencyMs = old <= 0 ? ms : old * 0.85 + ms * 0.15;
    }

    private void fail(String message) {
        if (closed.compareAndSet(false, true)) {
            try {
                errorListener.onDecoderError(message);
            } catch (Exception ignored) {
            }
        }
    }

    void stop() {
        closed.set(true);
        synchronized (queue) {
            queue.clear();
        }
        if (inputThread != null) inputThread.interrupt();
        if (outputThread != null) outputThread.interrupt();
        MediaCodec c = codec;
        codec = null;
        if (c != null) {
            try {
                c.stop();
            } catch (Exception ignored) {
            }
            try {
                c.release();
            } catch (Exception ignored) {
            }
        }
    }
}
