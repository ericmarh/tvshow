package com.tvshow.receiver;

/**
 * Shared A/V clock. Audio playback is the master; video frames are released
 * with a future SurfaceFlinger timestamp expressed on the same System.nanoTime() base.
 */
final class AvClock {
    interface PlaybackHeadProvider {
        int playbackHeadFrames();
    }

    private final Object lock = new Object();
    private boolean videoReady;
    private boolean started;
    private long anchorNs;
    private long basePtsUs;
    private long joinPtsUs = -1L;
    private int sampleRate = 48_000;
    private PlaybackHeadProvider provider;

    void markVideoReady() {
        synchronized (lock) {
            videoReady = true;
            lock.notifyAll();
        }
    }

    boolean isVideoReady() {
        synchronized (lock) {
            return videoReady;
        }
    }

    boolean isStarted() {
        synchronized (lock) {
            return started;
        }
    }

    void setJoinPtsUs(long ptsUs) {
        synchronized (lock) {
            joinPtsUs = ptsUs;
            lock.notifyAll();
        }
    }

    long getJoinPtsUs() {
        synchronized (lock) {
            return joinPtsUs;
        }
    }

    /** Current audio-master media position in microseconds (0 until the first frames). */
    long currentAudioPtsUs() {
        synchronized (lock) {
            if (!started || provider == null) return 0L;
            long head = provider.playbackHeadFrames();
            if (head <= 0) return basePtsUs + Math.max(0L, (System.nanoTime() - anchorNs) / 1000L);
            return basePtsUs + head * 1_000_000L / sampleRate;
        }
    }

    boolean awaitVideoReady(long timeoutMs) throws InterruptedException {
        long deadline = System.nanoTime() + timeoutMs * 1_000_000L;
        synchronized (lock) {
            while (!videoReady) {
                long remaining = deadline - System.nanoTime();
                if (remaining <= 0) return false;
                lock.wait(Math.max(1L, Math.min(250L, remaining / 1_000_000L)));
            }
            return true;
        }
    }

    void markStarted(long anchorNs, PlaybackHeadProvider provider, int sampleRate, long basePtsUs) {
        synchronized (lock) {
            this.provider = provider;
            this.sampleRate = sampleRate;
            this.anchorNs = anchorNs;
            this.basePtsUs = basePtsUs;
            this.started = true;
            lock.notifyAll();
        }
    }

    boolean awaitStarted(long timeoutMs) throws InterruptedException {
        long deadline = System.nanoTime() + timeoutMs * 1_000_000L;
        synchronized (lock) {
            while (!started) {
                long remaining = deadline - System.nanoTime();
                if (remaining <= 0) return false;
                lock.wait(Math.max(1L, Math.min(250L, remaining / 1_000_000L)));
            }
            return true;
        }
    }

    /** Absolute local System.nanoTime() at which this media PTS should reach the display. */
    long renderTimeNsFor(long ptsUs) {
        synchronized (lock) {
            final long now = System.nanoTime();
            if (!started || provider == null) return now;
            final int head = provider.playbackHeadFrames();
            if (head <= 0) {
                // The audio mixer has not consumed the first frame yet.
                return Math.max(now, anchorNs + (ptsUs - basePtsUs) * 1000L);
            }
            final long audioNowPtsUs = basePtsUs + (long) head * 1_000_000L / sampleRate;
            final long target = now + (ptsUs - audioNowPtsUs) * 1000L;
            return Math.max(now, target);
        }
    }
}
