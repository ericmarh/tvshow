package com.tvshow.receiver;

import java.io.ByteArrayOutputStream;
import java.util.Arrays;

/** Splits one Annex-B access unit into reusable codec configuration and frame payload. */
final class AnnexB {
    static final byte[] START_CODE = {0, 0, 0, 1};

    static final class Processed {
        byte[] payload;
        byte[] sps;
        byte[] pps;
        byte[] hevcConfig;
        byte[] combinedConfig;
        boolean hasConfig;
    }

    private AnnexB() {
    }

    static Processed process(byte[] data, boolean hevc) {
        Processed out = new Processed();
        ByteArrayOutputStream payload = new ByteArrayOutputStream(data.length);
        ByteArrayOutputStream vps = new ByteArrayOutputStream();
        ByteArrayOutputStream sps = new ByteArrayOutputStream();
        ByteArrayOutputStream pps = new ByteArrayOutputStream();
        boolean hasVps = false, hasSps = false, hasPps = false;

        int bodyStart = -1;
        int i = 0;
        final int n = data.length;
        while (i + 2 < n) {
            int scLen = 0;
            if (data[i] == 0 && data[i + 1] == 0) {
                if (data[i + 2] == 1) {
                    scLen = 3;
                } else if (i + 3 < n && data[i + 2] == 0 && data[i + 3] == 1) {
                    scLen = 4;
                }
            }
            if (scLen == 0) {
                i++;
                continue;
            }
            if (bodyStart >= 0 && i > bodyStart) {
                int type = nalType(data, bodyStart, hevc);
                if (hevc) {
                    if (type == 32) {
                        writeNal(vps, data, bodyStart, i);
                        hasVps = true;
                    } else if (type == 33) {
                        writeNal(sps, data, bodyStart, i);
                        hasSps = true;
                    } else if (type == 34) {
                        writeNal(pps, data, bodyStart, i);
                        hasPps = true;
                    } else {
                        writeNal(payload, data, bodyStart, i);
                    }
                } else {
                    if (type == 7) {
                        writeNal(sps, data, bodyStart, i);
                        hasSps = true;
                    } else if (type == 8) {
                        writeNal(pps, data, bodyStart, i);
                        hasPps = true;
                    } else {
                        writeNal(payload, data, bodyStart, i);
                    }
                }
            }
            bodyStart = i + scLen;
            i = bodyStart;
        }
        if (bodyStart >= 0 && bodyStart < n) {
            int type = nalType(data, bodyStart, hevc);
            if (hevc) {
                if (type == 32) {
                    writeNal(vps, data, bodyStart, n);
                    hasVps = true;
                } else if (type == 33) {
                    writeNal(sps, data, bodyStart, n);
                    hasSps = true;
                } else if (type == 34) {
                    writeNal(pps, data, bodyStart, n);
                    hasPps = true;
                } else {
                    writeNal(payload, data, bodyStart, n);
                }
            } else {
                if (type == 7) {
                    writeNal(sps, data, bodyStart, n);
                    hasSps = true;
                } else if (type == 8) {
                    writeNal(pps, data, bodyStart, n);
                    hasPps = true;
                } else {
                    writeNal(payload, data, bodyStart, n);
                }
            }
        }

        out.payload = payload.toByteArray();
        out.sps = hasSps ? sps.toByteArray() : null;
        out.pps = hasPps ? pps.toByteArray() : null;
        if (hevc) {
            ByteArrayOutputStream combined = new ByteArrayOutputStream();
            if (hasVps) combined.write(vps.toByteArray(), 0, vps.size());
            if (hasSps) combined.write(sps.toByteArray(), 0, sps.size());
            if (hasPps) combined.write(pps.toByteArray(), 0, pps.size());
            out.hevcConfig = combined.size() > 0 ? combined.toByteArray() : null;
            out.combinedConfig = out.hevcConfig;
            out.hasConfig = out.hevcConfig != null;
        } else {
            if (hasSps && hasPps) {
                byte[] combined = new byte[out.sps.length + out.pps.length];
                System.arraycopy(out.sps, 0, combined, 0, out.sps.length);
                System.arraycopy(out.pps, 0, combined, out.sps.length, out.pps.length);
                out.combinedConfig = combined;
                out.hasConfig = true;
            } else {
                out.combinedConfig = null;
                out.hasConfig = false;
            }
        }
        return out;
    }

    private static int nalType(byte[] data, int offset, boolean hevc) {
        if (offset >= data.length) return -1;
        int b = data[offset] & 0xFF;
        return hevc ? ((b >> 1) & 0x3F) : (b & 0x1F);
    }

    private static void writeNal(ByteArrayOutputStream out, byte[] data, int start, int end) {
        if (end <= start) return;
        out.write(START_CODE, 0, 4);
        out.write(data, start, end - start);
    }

    static boolean same(byte[] a, byte[] b) {
        return Arrays.equals(a, b);
    }
}
