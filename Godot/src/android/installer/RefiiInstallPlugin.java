package com.godot.game.refii;

import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Context;
import android.content.Intent;
import android.app.PendingIntent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.content.pm.PackageManager;
import android.content.pm.Signature;
import android.net.Uri;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.provider.DocumentsContract;
import android.provider.Settings;
import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import org.godotengine.godot.Godot;
import org.godotengine.godot.plugin.GodotPlugin;
import org.godotengine.godot.plugin.UsedByGodot;

/** Starts the installer service from the Compile action or the launcher's automatic recompile after an update. */
public final class RefiiInstallPlugin extends GodotPlugin {
    private WifiManager.MulticastLock multicast;

    public RefiiInstallPlugin(Godot godot) { super(godot); }
    @Override public String getPluginName() { return "RefiiInstall"; }

    /** Returns an actionable failure instead of starting an unprotected background build. */
    @UsedByGodot public String begin(String job) {
        try {
            Activity activity = getActivity();
            if (activity == null) return "Android activity is unavailable";
            if (!job.matches("job-[0-9a-f]{32}")) return "Invalid installation job";
            activity.startForegroundService(new Intent(activity, RefiiInstallService.class).putExtra("job", job));
            return "";
        } catch (RuntimeException error) { return error.toString(); }
    }

    /** Keeps the running game's process from being the first one Android kills while it is in the background. */
    @UsedByGodot public String play(String title) {
        try {
            Activity activity = getActivity();
            if (activity == null) return "Android activity is unavailable";
            activity.startForegroundService(new Intent(activity, RefiiPlayService.class).putExtra("title", title));
            return "";
        } catch (RuntimeException error) { return error.toString(); }
    }

    /**
     * RexNet finds co-op peers on the LAN through mDNS, which Android's Wi-Fi drops unless an app
     * holds a multicast lock. Held only while the game is in front, and only in a netplay export,
     * the one that declares CHANGE_WIFI_MULTICAST_STATE.
     */
    @Override public void onMainResume() {
        try {
            Activity activity = getActivity();
            if (activity == null || activity.checkSelfPermission(
                    android.Manifest.permission.CHANGE_WIFI_MULTICAST_STATE) != PackageManager.PERMISSION_GRANTED) return;
            if (multicast == null) {
                WifiManager wifi = (WifiManager) activity.getApplicationContext().getSystemService(Context.WIFI_SERVICE);
                if (wifi == null) return;
                multicast = wifi.createMulticastLock("refii-rexnet-mdns");
                multicast.setReferenceCounted(false);
            }
            multicast.acquire();
        } catch (RuntimeException ignored) {
            // Discovery falls back to direct connect; never fail the activity over it.
        }
    }

    /**
     * Opens a folder inside the save folder in Android's Files app, through {@link RefiiSavesProvider}.
     * {@code relative} is the folder's path from the save folder ("" for the save folder itself), with
     * "/" between names. Files apps that can't open a folder get the save folder's root instead.
     */
    @UsedByGodot public String openSaves(String relative) {
        try {
            Activity activity = getActivity();
            if (activity == null) return "Android activity is unavailable";
            String authority = RefiiSavesProvider.authority(activity);
            String folder = relative == null || relative.isEmpty()
                    ? RefiiSavesProvider.ROOT_ID : RefiiSavesProvider.ROOT_ID + "/" + relative;
            Intent open = new Intent(Intent.ACTION_VIEW)
                    .setDataAndType(DocumentsContract.buildDocumentUri(authority, folder),
                            DocumentsContract.Document.MIME_TYPE_DIR)
                    .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
            try {
                activity.startActivity(open);
            } catch (ActivityNotFoundException noFolderView) {
                activity.startActivity(new Intent(Intent.ACTION_VIEW)
                        .setDataAndType(DocumentsContract.buildRootUri(authority, RefiiSavesProvider.ROOT_ID),
                                DocumentsContract.Root.MIME_TYPE_ITEM)
                        .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION));
            }
            return "";
        } catch (RuntimeException error) { return error.toString(); }
    }

    /** Whether Android lets this app install packages: the player's one-time "Allow from this source". */
    @UsedByGodot public boolean canInstall() {
        Activity activity = getActivity();
        return activity != null && activity.getPackageManager().canRequestPackageInstalls();
    }

    /** Opens Android's "install unknown apps" switch for this app. */
    @UsedByGodot public String allowInstalls() {
        try {
            Activity activity = getActivity();
            if (activity == null) return "Android activity is unavailable";
            activity.startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                    Uri.parse("package:" + activity.getPackageName())));
            return "";
        } catch (RuntimeException error) { return error.toString(); }
    }

    /**
     * Installs a downloaded update over this app through a PackageInstaller session; Android shows
     * the player its confirmation. Returns at once: "" when the session is being written (its
     * outcome is {@link #installStatus}), "unknown-sources" when the player has not allowed this
     * app to install, or why the file cannot be this app's update. Only the launcher's own
     * download, the cache's update/update.apk, is taken.
     */
    @UsedByGodot public String installApk(String path) {
        try {
            Activity activity = getActivity();
            if (activity == null) return "Android activity is unavailable";
            File file = new File(path).getCanonicalFile();
            File folder = new File(activity.getCacheDir(), "update").getCanonicalFile();
            if (!folder.equals(file.getParentFile()) || !file.getName().equals("update.apk") || !file.isFile())
                return "The update is not the launcher's download";
            PackageManager packages = activity.getPackageManager();
            if (!packages.canRequestPackageInstalls()) return "unknown-sources";
            PackageInfo update = packages.getPackageArchiveInfo(file.getPath(), PackageManager.GET_SIGNING_CERTIFICATES);
            PackageInfo own = packages.getPackageInfo(activity.getPackageName(), PackageManager.GET_SIGNING_CERTIFICATES);
            if (update == null) return "The download is not an Android app";
            if (!activity.getPackageName().equals(update.packageName))
                return "The download is another app (" + update.packageName + ")";
            if (!signedBySameKey(own, update)) return "This build is signed with another key, so Android will not install it over the app";
            if (update.getLongVersionCode() < own.getLongVersionCode())
                return "This build is older than the app installed";
            RefiiUpdateReceiver.status = "copying";
            Context context = activity.getApplicationContext();
            new Thread(() -> commit(context, file), "refii-update-install").start();
            return "";
        } catch (IOException | PackageManager.NameNotFoundException | RuntimeException error) { return error.toString(); }
    }

    /** The last session's status, as {@link RefiiUpdateReceiver} keeps it. */
    @UsedByGodot public String installStatus() { return RefiiUpdateReceiver.status; }

    /** Whether the update carries this app's signing key, or a later key in a lineage that includes it. */
    private static boolean signedBySameKey(PackageInfo own, PackageInfo update) {
        if (own.signingInfo == null || update.signingInfo == null) return false;
        Signature[] history = update.signingInfo.hasMultipleSigners()
                ? update.signingInfo.getApkContentsSigners() : update.signingInfo.getSigningCertificateHistory();
        Signature[] current = own.signingInfo.hasMultipleSigners()
                ? own.signingInfo.getApkContentsSigners() : own.signingInfo.getSigningCertificateHistory();
        if (history == null || current == null || current.length == 0) return false;
        Signature mine = current[current.length - 1];
        for (Signature signature : history) if (signature.equals(mine)) return true;
        return false;
    }

    /** Writes the APK into a session and commits it; the receiver hears the outcome. A worker thread. */
    private static void commit(Context context, File file) {
        PackageInstaller installer = context.getPackageManager().getPackageInstaller();
        int session = -1;
        try {
            PackageInstaller.SessionParams params = new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
            params.setAppPackageName(context.getPackageName());
            params.setSize(file.length());
            if (Build.VERSION.SDK_INT >= 33) params.setPackageSource(PackageInstaller.PACKAGE_SOURCE_DOWNLOADED_FILE);
            session = installer.createSession(params);
            try (PackageInstaller.Session writing = installer.openSession(session)) {
                try (InputStream in = new FileInputStream(file); OutputStream out = writing.openWrite("base.apk", 0, file.length())) {
                    byte[] buffer = new byte[1 << 20];
                    for (int read; (read = in.read(buffer)) > 0; ) out.write(buffer, 0, read);
                    writing.fsync(out);
                }
                // Mutable: the installer fills in the status. Explicit, as Android 14 requires of a mutable one.
                PendingIntent done = PendingIntent.getBroadcast(context, session,
                        new Intent(context, RefiiUpdateReceiver.class).setPackage(context.getPackageName()),
                        PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_MUTABLE);
                writing.commit(done.getIntentSender());
            }
        } catch (IOException | RuntimeException error) {
            if (session >= 0) {
                try { installer.abandonSession(session); } catch (RuntimeException ignored) { }
            }
            RefiiUpdateReceiver.status = "failed:" + error.getMessage();
        }
    }

    @Override public void onMainPause() {
        if (multicast != null && multicast.isHeld()) multicast.release();
    }
}
