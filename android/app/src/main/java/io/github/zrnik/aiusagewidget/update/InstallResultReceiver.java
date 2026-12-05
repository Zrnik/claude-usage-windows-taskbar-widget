package io.github.zrnik.aiusagewidget.update;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.os.Build;

public final class InstallResultReceiver extends BroadcastReceiver {
    static final String SESSION = "update_session";
    static final String VERSION = "update_version";
    static final String AUTOMATIC = "automatic_update";

    @Override
    @SuppressWarnings("deprecation")
    public void onReceive(Context context, Intent result) {
        if (Intent.ACTION_MY_PACKAGE_REPLACED.equals(result.getAction())) {
            ApkUpdater.onPackageReplaced(context);
            return;
        }
        int session = result.getIntExtra(SESSION, -1);
        long version = result.getLongExtra(VERSION, 0);
        if (session < 0 || version <= 0) return;

        int status = result.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE);
        Intent confirmation = Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU
                ? result.getParcelableExtra(Intent.EXTRA_INTENT, Intent.class)
                : result.getParcelableExtra(Intent.EXTRA_INTENT);
        ApkUpdater.installResult(context, session, version, result.getBooleanExtra(AUTOMATIC, false),
                status, confirmation, result.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE));
    }
}
