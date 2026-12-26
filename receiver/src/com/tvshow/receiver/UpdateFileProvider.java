package com.tvshow.receiver;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;

import java.io.File;
import java.io.FileNotFoundException;

/**
 * Serves the single verified OTA APK in the app cache to the system package
 * installer. Used as the fallback on MIUI/HyperOS, which refuses in-app
 * self-update PackageInstaller sessions; the installer still shows its own
 * user confirmation dialog.
 */
public final class UpdateFileProvider extends ContentProvider {
    static final String AUTHORITY = "com.tvshow.receiver.update";
    static final String APK_NAME = "tvshow-update.apk";

    @Override
    public boolean onCreate() {
        return true;
    }

    @Override
    public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        if (!APK_NAME.equals(uri.getLastPathSegment()) || getContext() == null)
            throw new FileNotFoundException("Unknown update file");
        File file = new File(getContext().getCacheDir(), APK_NAME);
        if (!file.isFile()) throw new FileNotFoundException("Update APK not downloaded");
        return ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY);
    }

    @Override
    public String getType(Uri uri) {
        return "application/vnd.android.package-archive";
    }

    @Override
    public Cursor query(Uri uri, String[] projection, String selection, String[] selectionArgs,
                        String sortOrder) {
        return null;
    }

    @Override
    public Uri insert(Uri uri, ContentValues values) {
        return null;
    }

    @Override
    public int delete(Uri uri, String selection, String[] selectionArgs) {
        return 0;
    }

    @Override
    public int update(Uri uri, ContentValues values, String selection, String[] selectionArgs) {
        return 0;
    }
}
