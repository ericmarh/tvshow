package com.tvshow.receiver;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.util.Log;
import android.widget.Toast;

import java.io.File;

/** Receives the PackageInstaller commit result for the OTA self-update. */
public final class InstallResultReceiver extends BroadcastReceiver {
    static final String ACTION_INSTALL_RESULT = "com.tvshow.receiver.INSTALL_RESULT";
    private static final String TAG = "TVShow.Update";

    @Override
    public void onReceive(Context context, Intent intent) {
        if (intent == null) return;
        int status = intent.getIntExtra(PackageInstaller.EXTRA_STATUS,
                PackageInstaller.STATUS_FAILURE);
        String message = intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE);
        Log.i(TAG, "install result status=" + status + " message=" + message);
        if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            Intent confirm = intent.getParcelableExtra(Intent.EXTRA_INTENT);
            if (confirm != null) {
                confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                try {
                    context.startActivity(confirm);
                } catch (Exception e) {
                    Log.e(TAG, "Cannot launch install confirmation", e);
                    Toast.makeText(context, "无法打开系统安装确认", Toast.LENGTH_LONG).show();
                }
            }
        } else if (status == PackageInstaller.STATUS_SUCCESS) {
            Toast.makeText(context, "TVShow 更新已安装，请重新打开应用", Toast.LENGTH_LONG).show();
        } else {
            // MIUI/HyperOS aborts in-app self-update sessions (often reported
            // as "User rejected permissions") even when the permission is on.
            // Fall back to the normal system installer confirmation using our
            // read-only content URI for the verified cache APK.
            File fallbackApk = new File(context.getCacheDir(), UpdateFileProvider.APK_NAME);
            boolean fallback = (status == PackageInstaller.STATUS_FAILURE_ABORTED
                    || status == PackageInstaller.STATUS_FAILURE)
                    && UpdateClient.launchSystemInstaller(context, fallbackApk);
            if (!fallback) {
                Toast.makeText(context, "更新安装失败：" + (message == null ? status : message),
                        Toast.LENGTH_LONG).show();
            }
        }
    }
}
