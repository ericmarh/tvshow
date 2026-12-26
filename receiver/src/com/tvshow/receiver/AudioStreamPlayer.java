package com.tvshow.receiver;

import android.content.Context;
import android.media.AudioAttributes;
import android.media.AudioFocusRequest;
import android.media.AudioFormat;
import android.media.AudioManager;
import android.media.AudioTrack;
import android.media.AudioTimestamp;
import android.os.Build;
import android.os.Process;
import android.util.Log;

import java.io.IOException;
import java.util.TreeMap;
import java.util.Locale;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;

/**
 * Plays the sender's 48 kHz / 16-bit / stereo PCM stream. The track consumes
 * ~20 ms units in order; its playback head is the master clock for video.
 */
final class AudioStreamPlayer {
    private static final String TAG = "TVShow.Audio";
    static final int SAMPLE_RATE = 48_000;
    static final int FRAMES_PER_UNIT = 960;          // 20 ms
    static final int BYTES_PER_UNIT = FRAMES_PER_UNIT * 4;
    static final int UNIT_PTS_US = 20_000;
    private static final int PREBUFFER_UNITS = 2;

    interface ErrorListener {
        void onAudioError(String message);
    }

    private final Context appContext;
    private final AvClock clock;
    private final ErrorListener errorListener;
    private final Object lock = new Object();
    private final TreeMap<Integer, byte[]> queue = new TreeMap<>();
    private volatile boolean closed;
    private volatile boolean playing;
    private volatile AudioTrack track;
    private Thread thread;
    private int nextId;
    private AudioManager audioManager;
    private AudioFocusRequest focusRequest;
    private final AtomicLong pcmEnergy = new AtomicLong();
    private final AtomicLong pcmSamples = new AtomicLong();
    private final AtomicInteger pcmUnits = new AtomicInteger();
    private final Object timestampLock = new Object();
    private boolean timestampValid;
    private boolean timestampLogged;
    private long timestampQueryNs;
    private long timestampFrame;
    private long timestampNano;

    AudioStreamPlayer(Context context, AvClock clock, ErrorListener errorListener) {
        this.appContext = context.getApplicationContext();
        this.clock = clock;
        this.errorListener = errorListener;
    }

    void start() {
        thread = new Thread(this::run, "TVShow-AudioTrack");
        thread.start();
    }

    void enqueue(int frameId, long ptsUs, byte[] pcm) {
        if (closed || frameId < 0 || pcm == null || pcm.length != BYTES_PER_UNIT) return;
        synchronized (lock) {
            if (closed || frameId < nextId && nextId > PREBUFFER_UNITS) return;
            if (queue.size() > 260) {
                // More than five seconds of backlog means playback is stuck; keep fresh data only.
                int first = queue.firstKey();
                while (!queue.isEmpty() && queue.firstKey() < frameId - 64) queue.pollFirstEntry();
                Log.w(TAG, "Audio backlog trimmed (was " + first + ", now " + frameId + ")");
            }
            queue.put(frameId, pcm);
            long energy = 0;
            for (int i = 0; i + 1 < pcm.length; i += 2) {
                int s = (short) ((pcm[i] & 0xFF) | (pcm[i + 1] << 8));
                energy += (long) s * s;
            }
            pcmEnergy.addAndGet(energy);
            pcmSamples.addAndGet(pcm.length / 2);
            if (pcmUnits.incrementAndGet() % 50 == 0) {
                long e = pcmEnergy.getAndSet(0);
                long n = pcmSamples.getAndSet(0);
                if (n > 0) {
                    double rms = Math.sqrt((double) e / n) / 32768.0;
                    Log.i(TAG, String.format(Locale.US,
                            "PCM level rms=%.4f over %.2fs (level %s)",
                            rms, n / (2.0 * SAMPLE_RATE), rms > 0.001 ? "non-silent" : "silent"));
                }
            }
            lock.notifyAll();
        }
    }

    boolean isPlaying() {
        return playing;
    }

    private int playbackHeadFrames() {
        AudioTrack t = track;
        if (t == null) return 0;
        long now = System.nanoTime();
        synchronized (timestampLock) {
            try {
                // PlaybackHeadPosition is a consumed-frames counter, which can
                // exclude the audio HAL/DSP pipeline delay. AudioTimestamp is
                // the system's presentation-time estimate; using its frame
                // position at nanoTime (advanced at the sample rate) keeps the
                // video schedule aligned with the sound that is actually heard.
                if (!timestampValid || now - timestampQueryNs >= 20_000_000L) {
                    AudioTimestamp ts = new AudioTimestamp();
                    timestampQueryNs = now;
                    if (t.getTimestamp(ts) && ts.nanoTime > 0) {
                        timestampFrame = ts.framePosition;
                        timestampNano = ts.nanoTime;
                        timestampValid = true;
                        if (!timestampLogged) {
                            long raw = t.getPlaybackHeadPosition();
                            Log.i(TAG, "Audio clock source: AudioTimestamp; rawHead=" + raw
                                    + " presentedFrame=" + timestampFrame
                                    + " deltaMs=" + ((timestampFrame - raw) * 1000L / SAMPLE_RATE));
                            timestampLogged = true;
                        }
                    }
                }
                if (timestampValid) {
                    long delta = now - timestampNano;
                    if (delta >= -500_000_000L && delta < 5_000_000_000L) {
                        long frames = timestampFrame + delta * SAMPLE_RATE / 1_000_000_000L;
                        return (int) Math.max(0L, Math.min(Integer.MAX_VALUE, frames));
                    }
                }
                return Math.max(0, t.getPlaybackHeadPosition());
            } catch (Throwable e) {
                try {
                    return Math.max(0, t.getPlaybackHeadPosition());
                } catch (Throwable ignored) {
                    return 0;
                }
            }
        }
    }

    private void run() {
        Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO);
        AudioTrack localTrack = null;
        try {
            audioManager = (AudioManager) appContext.getSystemService(Context.AUDIO_SERVICE);
            AudioAttributes attributes = new AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                    .build();
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && audioManager != null) {
                focusRequest = new AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN)
                        .setAudioAttributes(attributes)
                        .setAcceptsDelayedFocusGain(false)
                        .setWillPauseWhenDucked(false)
                        .build();
                audioManager.requestAudioFocus(focusRequest);
            }

            int minBuffer = AudioTrack.getMinBufferSize(SAMPLE_RATE,
                    AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT);
            if (minBuffer <= 0) minBuffer = BYTES_PER_UNIT;
            // Keep just the platform's minimum low-latency buffer (about
            // 80-90 ms) instead of doubling it. The previous 160-180 ms buffer
            // raised AudioFlinger's reported track latency and therefore the
            // audibly-synced video delay (245 ms on the test tablet).
            int bufferBytes = Math.max(minBuffer, BYTES_PER_UNIT * 3);
            localTrack = new AudioTrack.Builder()
                    .setAudioAttributes(attributes)
                    .setAudioFormat(new AudioFormat.Builder()
                            .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                            .setSampleRate(SAMPLE_RATE)
                            .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                            .build())
                    .setBufferSizeInBytes(bufferBytes)
                    .setTransferMode(AudioTrack.MODE_STREAM)
                    .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
                    .build();
            if (localTrack.getState() != AudioTrack.STATE_INITIALIZED) {
                throw new IOException("AudioTrack 未初始化");
            }
            track = localTrack;

            // Do not start at audio unit 0: during decoder/codec warm-up the sender
            // has already streamed ~1 s of media. Join at the video keyframe PTS
            // selected by VideoDecoder so playback starts at the live edge instead
            // of carrying the whole startup backlog for the rest of the session.
            int startId = 0;
            long basePtsUs = 0;
            if (clock != null) {
                while (!closed && !clock.awaitVideoReady(200)) {
                    // Join keyframe selection in VideoDecoder calls markVideoReady().
                }
                if (closed) return;
                long joinPts = clock.getJoinPtsUs();
                if (joinPts < 0) joinPts = 0;
                // Start 20 ms ahead of the join keyframe so audio is already
                // playing by the time the first live video frame is decoded.
                startId = (int) Math.max(0L, joinPts / UNIT_PTS_US - 1);
                basePtsUs = (long) startId * UNIT_PTS_US;
            }

            byte[][] initial = new byte[PREBUFFER_UNITS][];
            synchronized (lock) {
                while (!closed) {
                    while (!queue.isEmpty() && queue.firstKey() < startId) queue.pollFirstEntry();
                    int present = 0;
                    for (int i = 0; i < PREBUFFER_UNITS; i++) {
                        if (queue.containsKey(startId + i)) present++;
                    }
                    if (present == PREBUFFER_UNITS) break;
                    lock.wait(20);
                }
                if (closed) return;
                for (int i = 0; i < PREBUFFER_UNITS; i++) initial[i] = queue.remove(startId + i);
            }
            for (byte[] unit : initial) writeFully(localTrack, unit);

            long playCallNs = System.nanoTime();
            localTrack.play();
            int latencyMs = outputLatencyMs();
            long anchorNs = playCallNs + latencyMs * 1_000_000L;
            if (clock != null) {
                clock.markStarted(anchorNs, this::playbackHeadFrames, SAMPLE_RATE, basePtsUs);
            }
            nextId = startId + PREBUFFER_UNITS;
            playing = true;
            Log.i(TAG, "Audio playback started: latencyEstimateMs=" + latencyMs
                    + " bufferBytes=" + bufferBytes + " firstUnit=" + startId);

            while (!closed) {
                byte[] unit = null;
                synchronized (lock) {
                    while (!closed) {
                        if (queue.containsKey(nextId)) {
                            unit = queue.remove(nextId);
                            break;
                        }
                        if (!queue.isEmpty() && queue.firstKey() > nextId) {
                            nextId = queue.firstKey();
                            continue;
                        }
                        if (!queue.isEmpty() && queue.firstKey() < nextId) {
                            queue.pollFirstEntry();
                            continue;
                        }
                        lock.wait(40);
                    }
                    if (closed) break;
                }
                if (unit == null) continue;
                writeFully(localTrack, unit);
                nextId++;
            }
        } catch (Throwable t) {
            if (!closed) {
                Log.e(TAG, "Audio playback failed", t);
                errorListener.onAudioError("音频输出失败：" + t.getMessage());
            }
        } finally {
            playing = false;
            if (localTrack != null) {
                try {
                    localTrack.stop();
                } catch (Exception ignored) {
                }
                try {
                    localTrack.release();
                } catch (Exception ignored) {
                }
            }
            track = null;
            if (audioManager != null && focusRequest != null) {
                try {
                    audioManager.abandonAudioFocusRequest(focusRequest);
                } catch (Exception ignored) {
                }
            }
            synchronized (lock) {
                queue.clear();
                lock.notifyAll();
            }
            Log.i(TAG, "Audio playback stopped");
        }
    }

    private int outputLatencyMs() {
        int value = 20;
        try {
            if (audioManager != null) {
                String s = audioManager.getProperty("android.media.property.OUTPUT_LATENCY");
                if (s != null) value = Integer.parseInt(s);
            }
        } catch (Exception ignored) {
        }
        return Math.max(5, Math.min(120, value));
    }

    private static void writeFully(AudioTrack t, byte[] data) throws IOException {
        int offset = 0;
        while (offset < data.length) {
            int n = t.write(data, offset, data.length - offset, AudioTrack.WRITE_BLOCKING);
            if (n < 0) throw new IOException("AudioTrack.write()=" + n);
            if (n == 0) {
                try {
                    Thread.sleep(1);
                } catch (InterruptedException e) {
                    Thread.currentThread().interrupt();
                    throw new IOException("音频写入被中断", e);
                }
            } else {
                offset += n;
            }
        }
    }

    void stop() {
        closed = true;
        synchronized (lock) {
            lock.notifyAll();
        }
        Thread t = thread;
        if (t != null) t.interrupt();
    }
}
