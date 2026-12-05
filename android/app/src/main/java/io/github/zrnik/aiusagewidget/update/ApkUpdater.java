package io.github.zrnik.aiusagewidget.update;

import android.app.Activity;
import android.app.AlertDialog;
import android.app.PendingIntent;
import android.app.job.JobInfo;
import android.app.job.JobScheduler;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.content.pm.PackageManager;
import android.content.pm.Signature;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.util.Log;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.lang.ref.WeakReference;
import java.util.Arrays;
import java.util.HashSet;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;

import io.github.zrnik.aiusagewidget.BuildConfig;
import io.github.zrnik.aiusagewidget.R;

public final class ApkUpdater {
    private static final String TAG = "ApkUpdater";
    private static final String AUTOMATIC = "automatic";
    private static final String LAST_CHECK = "last_check";
    private static final String CONFIRMATION_REQUIRED = "confirmation_required";
    private static final int JOB_ID = 17286;
    private static final long DAILY = TimeUnit.DAYS.toMillis(1);
    private static final ExecutorService EXECUTOR = Executors.newSingleThreadExecutor();
    private static final Handler MAIN = new Handler(Looper.getMainLooper());
    private static final AtomicInteger installSession = new AtomicInteger(-1);
    private static WeakReference<Activity> foreground = new WeakReference<>(null);
    private static long promptedVersion;

    private enum Trigger { MANUAL, FOREGROUND, BACKGROUND }

    private ApkUpdater() {}

    public static void addSettings(Activity activity, LinearLayout layout) {
        Context app = activity.getApplicationContext();
        TextView version = new TextView(activity);
        version.setText(activity.getString(R.string.installed_version, BuildConfig.VERSION_NAME));
        layout.addView(version);

        Button check = new Button(activity);
        if (!releaseBuild(app)) {
            check.setText(R.string.update_release_build_required);
            check.setEnabled(false);
            layout.addView(check);
            return;
        }

        CheckBox automatic = new CheckBox(activity);
        automatic.setText(R.string.update_automatic);
        automatic.setChecked(automatic(app));
        automatic.setOnCheckedChangeListener((button, checked) -> {
            preferences(app).edit().putBoolean(AUTOMATIC, checked).apply();
            schedule(app);
            if (checked) EXECUTOR.submit(() -> check(app, Trigger.FOREGROUND));
        });
        layout.addView(automatic);

        check.setText(R.string.update_check);
        check.setOnClickListener(view -> {
            check.setEnabled(false);
            toast(activity, "Checking for updates…");
            EXECUTOR.submit(() -> {
                check(app, Trigger.MANUAL);
                MAIN.post(() -> check.setEnabled(true));
            });
        });
        layout.addView(check);
    }

    public static void onAppStart(Activity activity) {
        foreground = new WeakReference<>(activity);
        Context app = activity.getApplicationContext();
        if (!releaseBuild(app)) return;
        schedule(app);
        if (automatic(app)) EXECUTOR.submit(() -> check(app, Trigger.FOREGROUND));
    }

    public static void onAppStop(Activity activity) {
        if (foreground.get() == activity) foreground.clear();
    }

    static void onPackageReplaced(Context context) {
        if (releaseBuild(context)) schedule(context);
    }

    private static void schedule(Context context) {
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        if (!automatic(context)) {
            scheduler.cancel(JOB_ID);
        } else if (scheduler.getPendingJob(JOB_ID) == null) {
            JobInfo job = new JobInfo.Builder(JOB_ID, new ComponentName(context, UpdateJobService.class))
                    .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                    .setPeriodic(DAILY)
                    .setPersisted(true)
                    .build();
            scheduler.schedule(job);
        }
    }

    static Future<?> submitBackgroundCheck(Context context, Runnable finished) {
        return EXECUTOR.submit(() -> {
            try {
                check(context, Trigger.BACKGROUND);
            } finally {
                MAIN.post(finished);
            }
        });
    }

    private static void check(Context context, Trigger trigger) {
        boolean manual = trigger == Trigger.MANUAL;
        SharedPreferences settings = preferences(context);
        if (!releaseBuild(context) || !manual && !automatic(context)) return;
        try {
            PackageManager packages = context.getPackageManager();
            PackageInfo installed = packages.getPackageInfo(context.getPackageName(), signatureFlags());
            File apk = new File(context.getFilesDir(), "update.apk");
            long stagedVersion = verifiedVersion(packages, installed, apk);
            if (stagedVersion == 0) apk.delete();

            boolean androidReleaseAvailable = false;
            long now = System.currentTimeMillis();
            long lastCheck = settings.getLong(LAST_CHECK, 0);
            if (trigger != Trigger.FOREGROUND || now < lastCheck || now - lastCheck >= DAILY) {
                try {
                    GitHubRelease latest = GitHubRelease.latest();
                    androidReleaseAvailable = latest != null;
                    if (latest != null && latest.versionCode > versionCode(installed)
                            && latest.versionCode > stagedVersion) {
                        File temporary = new File(context.getFilesDir(), "update-part.apk");
                        try {
                            latest.download(temporary);
                            if (verifiedVersion(packages, installed, temporary) != latest.versionCode) {
                                throw new IOException("APK package, version or signer differs from expected");
                            }
                            if (!temporary.renameTo(apk)) throw new IOException("Cannot stage update APK");
                            stagedVersion = latest.versionCode;
                        } finally {
                            temporary.delete();
                        }
                    }
                    settings.edit().putLong(LAST_CHECK, now).apply();
                } catch (Exception error) {
                    if (stagedVersion == 0) throw error;
                    Log.w(TAG, "Unable to check for a newer APK", error);
                }
            }

            if (Thread.currentThread().isInterrupted() || !manual && !automatic(context)) return;
            if (stagedVersion == 0) {
                if (manual) {
                    report(context.getString(androidReleaseAvailable
                            ? R.string.update_current : R.string.update_no_android_release));
                }
                return;
            }

            boolean installsAllowed = packages.canRequestPackageInstalls();
            boolean silent = !manual && Build.VERSION.SDK_INT >= Build.VERSION_CODES.S
                    && settings.getLong(CONFIRMATION_REQUIRED, 0) != stagedVersion;
            if (installsAllowed && (manual || silent)) {
                install(context, apk, stagedVersion, !manual);
            } else {
                prompt(context, stagedVersion, manual);
            }
        } catch (Exception error) {
            Log.w(TAG, "APK update failed", error);
            if (manual) report("Couldn’t update the app. Try again later.");
        }
    }

    private static void prompt(Context context, long version, boolean manual) {
        MAIN.post(() -> {
            Activity activity = foreground.get();
            if (activity == null || activity.isFinishing() || activity.isDestroyed()
                    || !manual && (!automatic(context) || promptedVersion == version)) return;
            promptedVersion = version;
            boolean allowed = activity.getPackageManager().canRequestPackageInstalls();
            String message = allowed ? "Android requires confirmation to install the update."
                    : "Allow installs from AI Usage Widget in Android settings, then check for updates again.";
            new AlertDialog.Builder(activity)
                    .setTitle("Update available")
                    .setMessage(message)
                    .setPositiveButton(allowed ? "Install" : "Open settings", (dialog, button) -> {
                        if (allowed) {
                            EXECUTOR.submit(() -> check(context, Trigger.MANUAL));
                        } else {
                            Intent permission = new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                                    Uri.fromParts("package", context.getPackageName(), null));
                            try {
                                activity.startActivity(permission);
                            } catch (RuntimeException error) {
                                toast(activity, "Android blocked access to install settings.");
                            }
                        }
                    })
                    .setNegativeButton("Later", null)
                    .show();
        });
    }

    private static long verifiedVersion(PackageManager packages, PackageInfo installed, File file) {
        if (!file.isFile()) return 0;
        PackageInfo downloaded = packages.getPackageArchiveInfo(file.getPath(), signatureFlags());
        if (downloaded == null || !installed.packageName.equals(downloaded.packageName)
                || versionCode(downloaded) <= versionCode(installed)) return 0;
        Signature[] installedSigners = signers(installed);
        Signature[] downloadedSigners = signers(downloaded);
        if (installedSigners == null || downloadedSigners == null || installedSigners.length == 0
                || !new HashSet<>(Arrays.asList(installedSigners))
                .equals(new HashSet<>(Arrays.asList(downloadedSigners)))) return 0;
        return versionCode(downloaded);
    }

    @SuppressWarnings("deprecation")
    private static int signatureFlags() {
        return Build.VERSION.SDK_INT >= Build.VERSION_CODES.P
                ? PackageManager.GET_SIGNING_CERTIFICATES : PackageManager.GET_SIGNATURES;
    }

    @SuppressWarnings("deprecation")
    private static Signature[] signers(PackageInfo info) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.P) return info.signatures;
        return info.signingInfo == null ? null : info.signingInfo.getApkContentsSigners();
    }

    @SuppressWarnings("deprecation")
    private static long versionCode(PackageInfo info) {
        return Build.VERSION.SDK_INT >= Build.VERSION_CODES.P ? info.getLongVersionCode() : info.versionCode;
    }

    private static void install(Context context, File apk, long version, boolean automatic) throws IOException {
        if (installSession.get() != -1) return;

        PackageInstaller installer = context.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams params = new PackageInstaller.SessionParams(
                PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        params.setAppPackageName(context.getPackageName());
        params.setSize(apk.length());
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            params.setRequireUserAction(automatic
                    ? PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED
                    : PackageInstaller.SessionParams.USER_ACTION_REQUIRED);
        }
        int id = installer.createSession(params);
        installSession.set(id);
        boolean committed = false;
        try (PackageInstaller.Session session = installer.openSession(id)) {
            try (FileInputStream input = new FileInputStream(apk);
                 OutputStream output = session.openWrite("base.apk", 0, apk.length())) {
                byte[] buffer = new byte[32 * 1024];
                int count;
                while ((count = input.read(buffer)) != -1) {
                    if (Thread.currentThread().isInterrupted()) throw new IOException("Update interrupted");
                    output.write(buffer, 0, count);
                }
                session.fsync(output);
            }
            Intent result = new Intent(context, InstallResultReceiver.class)
                    .putExtra(InstallResultReceiver.SESSION, id)
                    .putExtra(InstallResultReceiver.VERSION, version)
                    .putExtra(InstallResultReceiver.AUTOMATIC, automatic);
            int flags = Build.VERSION.SDK_INT >= Build.VERSION_CODES.S ? PendingIntent.FLAG_MUTABLE : 0;
            PendingIntent status = PendingIntent.getBroadcast(context, id, result, flags);
            session.commit(status.getIntentSender());
            committed = true;
        } finally {
            if (!committed) {
                installSession.compareAndSet(id, -1);
                installer.abandonSession(id);
            }
        }
    }

    static void installResult(Context context, int session, long version, boolean automatic, int status,
                              Intent confirmation, String reason) {
        Activity activity = foreground.get();
        if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            if (confirmation != null && activity != null && !activity.isFinishing() && !activity.isDestroyed()
                    && (!automatic || automatic(context))) {
                try {
                    activity.startActivity(confirmation);
                    return;
                } catch (RuntimeException error) {
                    Log.w(TAG, "Unable to open Android installer", error);
                }
            }
            installSession.compareAndSet(session, -1);
            preferences(context).edit().putLong(CONFIRMATION_REQUIRED, version).apply();
            try {
                context.getPackageManager().getPackageInstaller().abandonSession(session);
            } catch (RuntimeException error) {
                Log.w(TAG, "Unable to abandon unconfirmed install session", error);
            }
            return;
        }

        installSession.compareAndSet(session, -1);
        if (status != PackageInstaller.STATUS_SUCCESS) {
            if (automatic) preferences(context).edit().putLong(CONFIRMATION_REQUIRED, version).apply();
            Log.i(TAG, "Install finished with status " + status + ": " + reason);
            if (!automatic && status != PackageInstaller.STATUS_FAILURE_ABORTED) {
                report("Android could not install the update.");
            }
        }
    }

    private static boolean releaseBuild(Context context) {
        return (context.getApplicationInfo().flags & ApplicationInfo.FLAG_DEBUGGABLE) == 0;
    }

    private static boolean automatic(Context context) {
        return preferences(context).getBoolean(AUTOMATIC, true);
    }

    private static SharedPreferences preferences(Context context) {
        return context.getSharedPreferences("apk_updates", Context.MODE_PRIVATE);
    }

    private static void report(String message) {
        MAIN.post(() -> {
            Activity activity = foreground.get();
            if (activity != null) toast(activity, message);
        });
    }

    private static void toast(Activity activity, String message) {
        Toast.makeText(activity, message, Toast.LENGTH_SHORT).show();
    }
}
