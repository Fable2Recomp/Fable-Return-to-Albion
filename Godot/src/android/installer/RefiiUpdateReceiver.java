package com.godot.game.refii;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.os.Build;

/**
 * Hears the outcome of an update's install session (RefiiInstallPlugin.installApk) and keeps it for
 * the launcher, which polls {@link #status}. Android's confirmation screen is started from here.
 * A successful install replaces the app and ends its process, so "installed" is rarely seen.
 */
public final class RefiiUpdateReceiver extends BroadcastReceiver {
    /** "", copying, confirm, installed, aborted, incompatible, storage, or failed:&lt;code&gt;:&lt;message&gt;. */
    static volatile String status = "";

    // The untyped getParcelableExtra is the only one before Android 13 (API 33).
    @SuppressWarnings("deprecation")
    @Override public void onReceive(Context context, Intent intent) {
        int code = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE);
        switch (code) {
            case PackageInstaller.STATUS_PENDING_USER_ACTION: {
                Intent confirm = Build.VERSION.SDK_INT >= 33
                        ? intent.getParcelableExtra(Intent.EXTRA_INTENT, Intent.class)
                        : intent.getParcelableExtra(Intent.EXTRA_INTENT);
                if (confirm == null) { status = "failed:" + code + ":no confirmation screen"; return; }
                try {
                    context.startActivity(confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
                    status = "confirm";
                } catch (RuntimeException error) { status = "failed:" + code + ":" + error.getMessage(); }
                return;
            }
            case PackageInstaller.STATUS_SUCCESS: status = "installed"; return;
            case PackageInstaller.STATUS_FAILURE_ABORTED: status = "aborted"; return;
            case PackageInstaller.STATUS_FAILURE_CONFLICT:
            case PackageInstaller.STATUS_FAILURE_INCOMPATIBLE: status = "incompatible"; return;
            case PackageInstaller.STATUS_FAILURE_STORAGE: status = "storage"; return;
            default:
                status = "failed:" + code + ":" + intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE);
        }
    }
}
