package io.github.zrnik.aiusagewidget;

import android.app.PendingIntent;
import android.appwidget.AppWidgetManager;
import android.appwidget.AppWidgetProvider;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.SystemClock;
import android.text.format.DateUtils;
import android.util.SizeF;
import android.view.View;
import android.widget.RemoteViews;
import android.widget.Toast;

import androidx.annotation.RequiresApi;
import androidx.core.os.BundleCompat;

import java.time.Duration;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

public class UsageWidget extends AppWidgetProvider {
    private static final String ACTION_TAP = BuildConfig.APPLICATION_ID + ".TAP";
    private static final long TAP_WINDOW_MILLIS = 1_000;
    private static final long STALE_AFTER_MILLIS = Duration.ofHours(1).toMillis();
    private static final int MAX_REMOTE_VIEWS_SIZES = 16;
    private static int widgetId = AppWidgetManager.INVALID_APPWIDGET_ID;
    private static int tapCount;
    private static long firstTap;

    public static final class Narrow extends UsageWidget {}

    public static final class Wide extends UsageWidget {}

    enum Size {
        NARROW(Narrow.class, 2, R.string.widget_narrow_title),
        STANDARD(UsageWidget.class, 3, R.string.widget_standard_title),
        WIDE(Wide.class, 4, R.string.widget_wide_title);

        final Class<? extends UsageWidget> provider;
        final int columns;
        final int title;

        Size(Class<? extends UsageWidget> provider, int columns, int title) {
            this.provider = provider;
            this.columns = columns;
            this.title = title;
        }

        ComponentName component(Context context) {
            return new ComponentName(context, provider);
        }
    }

    @Override
    public void onUpdate(Context context, AppWidgetManager manager, int[] ids) {
        updateAll(context);
        RefreshJob.syncPeriodicSchedule(context);
        if (ids.length > 0 && new WidgetPreferences(context).connection().isConfigured()) {
            RefreshJob.schedule(context, false);
        }
    }

    @Override
    public void onDisabled(Context context) {
        RefreshJob.syncPeriodicSchedule(context);
    }

    @Override
    public void onDeleted(Context context, int[] ids) {
        for (int id : ids) {
            WidgetSettings.clear(context, id);
        }
    }

    @Override
    public void onAppWidgetOptionsChanged(Context context, AppWidgetManager manager, int id, Bundle options) {
        updateWidget(context, id);
    }

    @Override
    public void onReceive(Context context, Intent intent) {
        super.onReceive(context, intent);
        String action = intent.getAction();
        if (ACTION_TAP.equals(action)) {
            handleTap(context, intent);
        } else if (Intent.ACTION_MY_PACKAGE_REPLACED.equals(action)) {
            RefreshJob.syncPeriodicSchedule(context);
            updateAll(context);
        }
    }

    private static void handleTap(Context context, Intent tap) {
        int tappedWidget = tap.getIntExtra(AppWidgetManager.EXTRA_APPWIDGET_ID,
                AppWidgetManager.INVALID_APPWIDGET_ID);
        long now = SystemClock.elapsedRealtime();
        if (tapCount == 0 || widgetId != tappedWidget || now - firstTap > TAP_WINDOW_MILLIS) {
            widgetId = tappedWidget;
            firstTap = now;
            tapCount = 1;
            if (!RefreshJob.schedule(context, true)) {
                Toast.makeText(context, R.string.refresh_failed, Toast.LENGTH_SHORT).show();
            }
        } else if (++tapCount == 3) {
            tapCount = 0;
            context.startActivity(new Intent(context, DetailsActivity.class)
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    .putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, tappedWidget)
                    .putExtra(DetailsActivity.EXTRA_ACCOUNT_ID,
                            tap.getStringExtra(DetailsActivity.EXTRA_ACCOUNT_ID))
                    .putExtra(DetailsActivity.EXTRA_LIMIT_KEY,
                            tap.getStringExtra(DetailsActivity.EXTRA_LIMIT_KEY)));
        }
    }

    static void updateAll(Context context) {
        AppWidgetManager manager = AppWidgetManager.getInstance(context);
        WidgetPreferences preferences = new WidgetPreferences(context);
        UsageData.Snapshot snapshot = null;
        for (Size size : Size.values()) {
            int[] ids = manager.getAppWidgetIds(size.component(context));
            if (ids.length == 0) {
                continue;
            }
            if (snapshot == null) {
                snapshot = preferences.snapshot();
            }
            for (int id : ids) {
                renderWidget(context, manager, preferences, snapshot, id, size.columns);
            }
        }
    }

    static void updateWidget(Context context, int id) {
        AppWidgetManager manager = AppWidgetManager.getInstance(context);
        var info = manager.getAppWidgetInfo(id);
        if (info == null) {
            return;
        }
        for (Size size : Size.values()) {
            if (size.component(context).equals(info.provider)) {
                WidgetPreferences preferences = new WidgetPreferences(context);
                renderWidget(context, manager, preferences, preferences.snapshot(), id, size.columns);
                return;
            }
        }
    }

    private static void renderWidget(Context context, AppWidgetManager manager, WidgetPreferences preferences,
            UsageData.Snapshot snapshot, int id, int capacity) {
        WidgetSettings settings = new WidgetSettings(context, id);
        List<WidgetStrip.Column> columns = WidgetStrip.columns(context, preferences, settings, snapshot);
        RemoteViews views = Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && WidgetStrip.hasCustomWidths(columns, capacity)
                ? sizedWidgetViews(context, preferences, columns, id, capacity, manager.getAppWidgetOptions(id))
                : widgetViews(context, preferences, columns, id, capacity, 0);
        manager.updateAppWidget(id, views);
    }

    @RequiresApi(Build.VERSION_CODES.S)
    private static RemoteViews sizedWidgetViews(Context context, WidgetPreferences preferences,
            List<WidgetStrip.Column> columns, int id, int capacity, Bundle options) {
        List<SizeF> sizes = BundleCompat.getParcelableArrayList(options, AppWidgetManager.OPTION_APPWIDGET_SIZES,
                SizeF.class);
        if (sizes != null && !sizes.isEmpty()) {
            Map<SizeF, RemoteViews> variants = new LinkedHashMap<>();
            for (SizeF size : sizes) {
                if (size.getWidth() > 0 && size.getHeight() > 0) {
                    variants.put(size, widgetViews(context, preferences, columns, id, capacity, size.getWidth()));
                }
                if (variants.size() == MAX_REMOTE_VIEWS_SIZES) {
                    break;
                }
            }
            if (!variants.isEmpty()) {
                return new RemoteViews(variants);
            }
        }

        int portraitWidth = options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH);
        int landscapeWidth = options.getInt(AppWidgetManager.OPTION_APPWIDGET_MAX_WIDTH);
        RemoteViews portrait = widgetViews(context, preferences, columns, id, capacity, portraitWidth);
        return landscapeWidth > portraitWidth
                ? new RemoteViews(widgetViews(context, preferences, columns, id, capacity, landscapeWidth), portrait)
                : portrait;
    }

    static boolean hasWidgets(Context context) {
        AppWidgetManager manager = AppWidgetManager.getInstance(context);
        for (Size size : Size.values()) {
            if (manager.getAppWidgetIds(size.component(context)).length > 0) {
                return true;
            }
        }
        return false;
    }

    static String status(Context context, WidgetPreferences preferences) {
        long updatedAt = preferences.storage.getLong(WidgetPreferences.UPDATED_AT, 0);
        String error = preferences.storage.getString(WidgetPreferences.ERROR, "");
        if (updatedAt == 0) {
            return error;
        }
        String time = DateUtils.formatDateTime(context, updatedAt,
                DateUtils.FORMAT_SHOW_DATE | DateUtils.FORMAT_ABBREV_MONTH | DateUtils.FORMAT_SHOW_TIME);
        if (!error.isEmpty()) {
            return context.getString(R.string.refresh_failed_cached, error, time);
        }
        int message = System.currentTimeMillis() - updatedAt >= STALE_AFTER_MILLIS
                ? R.string.stale_data : R.string.last_update;
        return context.getString(message, time);
    }

    static PendingIntent tapIntent(Context context, int id, String accountId, String limitKey) {
        Uri.Builder target = new Uri.Builder().scheme("aiusage").authority("widget").appendPath(Integer.toString(id));
        if (accountId != null) {
            target.appendPath(accountId);
        }
        if (limitKey != null) {
            target.appendPath(limitKey);
        }
        Intent tap = new Intent(context, UsageWidget.class).setAction(ACTION_TAP).setData(target.build())
                .addFlags(Intent.FLAG_RECEIVER_FOREGROUND)
                .putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, id)
                .putExtra(DetailsActivity.EXTRA_ACCOUNT_ID, accountId)
                .putExtra(DetailsActivity.EXTRA_LIMIT_KEY, limitKey);
        return PendingIntent.getBroadcast(context, id, tap, PendingIntent.FLAG_IMMUTABLE);
    }

    private static RemoteViews widgetViews(Context context, WidgetPreferences preferences,
            List<WidgetStrip.Column> columns, int id, int capacity, float launcherWidth) {
        boolean configured = preferences.connection().isConfigured();
        RemoteViews views = new RemoteViews(context.getPackageName(), R.layout.usage_widget);
        PendingIntent tap = configured
                ? tapIntent(context, id, null, null)
                : PendingIntent.getActivity(context, id, new Intent(context, MainActivity.class)
                        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK), PendingIntent.FLAG_IMMUTABLE);
        views.setOnClickPendingIntent(android.R.id.background, tap);
        views.setOnClickPendingIntent(R.id.widget_empty, tap);
        views.setOnClickPendingIntent(R.id.widget_status, tap);
        views.setOnClickPendingIntent(R.id.widget_more, tap);
        views.setOnClickPendingIntent(R.id.widget_version, tap);
        views.setTextViewText(R.id.widget_version, context.getString(R.string.widget_version, BuildConfig.VERSION_NAME));
        views.setContentDescription(R.id.widget_version,
                context.getString(R.string.installed_version, BuildConfig.VERSION_NAME));
        WidgetStrip.render(context, views, columns, id, capacity, launcherWidth);
        setStatusViews(context, preferences, views, configured);
        return views;
    }

    private static void setStatusViews(Context context, WidgetPreferences preferences, RemoteViews views,
            boolean configured) {
        int emptyText = R.string.setup_required;
        if (configured) {
            emptyText = preferences.storage.contains(WidgetPreferences.SNAPSHOT)
                    ? R.string.no_visible_limits : R.string.waiting_for_usage;
        }
        views.setTextViewText(R.id.widget_empty, context.getString(emptyText));

        long updatedAt = preferences.storage.getLong(WidgetPreferences.UPDATED_AT, 0);
        String error = preferences.storage.getString(WidgetPreferences.ERROR, "");
        boolean stale = updatedAt > 0 && System.currentTimeMillis() - updatedAt >= STALE_AFTER_MILLIS;
        if (error.isEmpty() && !stale) {
            views.setViewVisibility(R.id.widget_status, View.GONE);
            return;
        }

        String warning = updatedAt > 0
                ? context.getString(R.string.widget_saved,
                        DateUtils.formatDateTime(context, updatedAt, DateUtils.FORMAT_SHOW_TIME))
                : error;
        views.setViewVisibility(R.id.widget_status, View.VISIBLE);
        views.setTextViewText(R.id.widget_status, warning);
        views.setContentDescription(R.id.widget_status, status(context, preferences));
    }
}
