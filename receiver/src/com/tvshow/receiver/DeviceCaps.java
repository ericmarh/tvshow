package com.tvshow.receiver;

import android.content.Context;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.media.MediaFormat;
import android.os.Build;
import android.provider.Settings;
import android.util.DisplayMetrics;
import android.util.Log;

import org.json.JSONException;
import org.json.JSONObject;

/** Queries the tablet/TV decoder capabilities advertised to the PC sender. */
final class DeviceCaps {
    private static final String TAG = "TVShow.Caps";

    final boolean hevc4k;
    final boolean h264_4k;
    final boolean hevc1080;
    final boolean h264_1080;
    final int displayWidth;
    final int displayHeight;
    final String deviceName;

    private DeviceCaps(boolean hevc4k, boolean h264_4k, boolean hevc1080,
                       boolean h264_1080, int dw, int dh, String name) {
        this.hevc4k = hevc4k;
        this.h264_4k = h264_4k;
        this.hevc1080 = hevc1080;
        this.h264_1080 = h264_1080;
        this.displayWidth = dw;
        this.displayHeight = dh;
        this.deviceName = name;
    }

    static DeviceCaps query(Context context) {
        DisplayMetrics dm = context.getResources().getDisplayMetrics();
        int dw = Math.max(dm.widthPixels, dm.heightPixels);
        int dh = Math.min(dm.widthPixels, dm.heightPixels);
        String name = "";
        try {
            // TCL/FFALCON TVs report a platform name in Build.MODEL and
            // Settings.Global.DEVICE_NAME; persist.sys.tvname carries the
            // user-facing sales model shown in the sender's device list.
            Class<?> props = Class.forName("android.os.SystemProperties");
            Object tvName = props.getMethod("get", String.class).invoke(null, "persist.sys.tvname");
            if (tvName instanceof String) name = ((String) tvName).trim();
        } catch (Throwable ignored) {
        }
        try {
            if (name.isEmpty()) {
                name = Settings.Global.getString(context.getContentResolver(), Settings.Global.DEVICE_NAME);
            }
        } catch (Exception ignored) {
        }
        if (name == null || name.trim().isEmpty()) {
            String manufacturer = Build.MANUFACTURER == null ? "" : Build.MANUFACTURER.trim();
            String model = Build.MODEL == null ? "Android TV" : Build.MODEL.trim();
            name = manufacturer.isEmpty() || model.toLowerCase().startsWith(manufacturer.toLowerCase())
                    ? model : manufacturer + " " + model;
        }
        boolean hevc4k = isHardwareDecoder("video/hevc", 3840, 2160, 60);
        boolean h264_4k = isHardwareDecoder("video/avc", 3840, 2160, 60);
        boolean hevc1080 = isHardwareDecoder("video/hevc", 1920, 1080, 60);
        boolean h264_1080 = isHardwareDecoder("video/avc", 1920, 1080, 60);
        DeviceCaps caps = new DeviceCaps(hevc4k, h264_4k, hevc1080, h264_1080,
                dw, dh, name.trim());
        Log.i(TAG, "name=" + caps.deviceName + " display=" + dw + "x" + dh
                + " hevc4k=" + hevc4k + " h264_4k=" + h264_4k
                + " hevc1080=" + hevc1080 + " h264_1080=" + h264_1080);
        return caps;
    }

    private static boolean isHardwareDecoder(String mime, int width, int height, int fps) {
        try {
            MediaFormat format = MediaFormat.createVideoFormat(mime, width, height);
            format.setInteger(MediaFormat.KEY_FRAME_RATE, fps);
            format.setInteger(MediaFormat.KEY_BIT_RATE, 40_000_000);
            String codecName = new MediaCodecList(MediaCodecList.REGULAR_CODECS)
                    .findDecoderForFormat(format);
            if (codecName == null) return false;
            boolean software = codecName.startsWith("OMX.google.") || codecName.startsWith("c2.android.");
            Log.i(TAG, mime + " " + width + "x" + height + "@" + fps + " -> " + codecName
                    + (software ? " (software, ignored)" : ""));
            return !software;
        } catch (Exception e) {
            Log.w(TAG, "Decoder query failed for " + mime + " " + width + "x" + height, e);
            return false;
        }
    }

    JSONObject helloJson(int controlPort) throws JSONException {
        JSONObject o = new JSONObject();
        o.put("type", "hello");
        o.put("device", deviceName);
        o.put("model", Build.MODEL == null ? "Android" : Build.MODEL);
        o.put("manufacturer", Build.MANUFACTURER == null ? "" : Build.MANUFACTURER);
        o.put("sdk", Build.VERSION.SDK_INT);
        o.put("hevc", hevc4k);
        o.put("h264", h264_4k || h264_1080);
        o.put("h264_4k", h264_4k);
        o.put("hevc1080", hevc1080);
        o.put("displayWidth", displayWidth);
        o.put("displayHeight", displayHeight);
        o.put("app", "TVShow");
        o.put("version", "1.0.0");
        return o;
    }
}
