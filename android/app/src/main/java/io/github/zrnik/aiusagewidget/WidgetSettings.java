package io.github.zrnik.aiusagewidget;

import android.content.Context;
import android.content.SharedPreferences;
import android.os.Bundle;

import java.util.Map;

final class WidgetSettings {
    static final String TOGGL = "toggl";
    static final int MIN_WIDTH_PERCENT = 1;
    static final int MAX_WIDTH_PERCENT = 100;
    private static final String PREFERENCES = "widget-display";

    private final WidgetPreferences defaults;
    private final SharedPreferences storage;
    private final String prefix;

    WidgetSettings(Context context, int widgetId) {
        defaults = new WidgetPreferences(context);
        storage = context.getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE);
        prefix = prefix(widgetId);
    }

    boolean accountVisible(UsageData.Account account) {
        return storage.getBoolean(prefix + accountKey(account), defaults.serviceVisible(account.service()));
    }

    boolean limitVisible(UsageData.Account account, UsageData.Limit limit) {
        return storage.getBoolean(prefix + WidgetPreferences.limitKey(account, limit),
                defaults.limitVisible(account, limit));
    }

    boolean togglVisible() {
        return storage.getBoolean(prefix + TOGGL, defaults.togglVisible());
    }

    Integer columnWidthPercent(String columnKey) {
        int width = storage.getInt(prefix + widthKey(columnKey), 0);
        return validWidth(width) ? width : null;
    }

    boolean hasOverrides() {
        return storage.getAll().keySet().stream().anyMatch(key -> key.startsWith(prefix));
    }

    void save(Bundle visibility, Map<String, Integer> widths) {
        SharedPreferences.Editor editor = storage.edit();
        for (String key : visibility.keySet()) {
            editor.putBoolean(prefix + key, visibility.getBoolean(key));
        }
        widths.forEach((column, width) -> {
            String key = prefix + widthKey(column);
            if (width == null) {
                editor.remove(key);
            } else {
                editor.putInt(key, width);
            }
        });
        editor.apply();
    }

    static void clear(Context context, int widgetId) {
        SharedPreferences storage = context.getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE);
        SharedPreferences.Editor editor = storage.edit();
        String prefix = prefix(widgetId);
        for (String key : storage.getAll().keySet()) {
            if (key.startsWith(prefix)) {
                editor.remove(key);
            }
        }
        editor.apply();
    }

    static String accountKey(UsageData.Account account) {
        return "account:" + account.service().key + ":" + account.id();
    }

    static boolean validWidth(int width) {
        return width >= MIN_WIDTH_PERCENT && width <= MAX_WIDTH_PERCENT;
    }

    private static String widthKey(String columnKey) {
        return "width:" + columnKey;
    }

    private static String prefix(int widgetId) {
        return widgetId + ":";
    }
}
