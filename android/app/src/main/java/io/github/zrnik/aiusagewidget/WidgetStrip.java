package io.github.zrnik.aiusagewidget;

import android.content.Context;
import android.view.View;
import android.widget.RemoteViews;

import java.text.NumberFormat;
import java.util.ArrayList;
import java.util.Currency;
import java.util.List;
import java.util.Locale;

final class WidgetStrip {
    private static final int MAX_BARS = 2;

    record Column(String title, String accountId, List<Bar> bars, int extraLimits) {}
    record Bar(String key, String title, String description, String value, double utilization, boolean showProgress) {}

    static List<Column> columns(Context context, WidgetPreferences preferences) {
        UsageData.Snapshot snapshot = preferences.snapshot();
        List<Column> columns = new ArrayList<>();
        NumberFormat percent = NumberFormat.getPercentInstance();
        for (UsageData.Account account : snapshot.accounts()) {
            if (!preferences.serviceVisible(account.service())) {
                continue;
            }

            List<Bar> bars = new ArrayList<>();
            int visibleLimits = 0;
            for (UsageData.Limit limit : account.limits()) {
                if (!preferences.limitVisible(account, limit)) {
                    continue;
                }
                visibleLimits++;
                if (bars.size() < MAX_BARS) {
                    bars.add(new Bar(limit.label(), compactLabel(limit), limit.displayLabel(),
                            percent.format(limit.utilization() / 100),
                            limit.utilization(), true));
                }
            }
            if (bars.isEmpty()) {
                if (!account.hasError() && !account.limits().isEmpty()) {
                    continue;
                }
                String message = context.getString(account.hasError() ? R.string.account_error : R.string.no_limits);
                bars.add(new Bar(null, message, message, "", 0, false));
            }
            columns.add(new Column(account.service().title, account.id(), bars, Math.max(0, visibleLimits - MAX_BARS)));
        }
        if (preferences.togglVisible() && snapshot.toggl() != null) {
            columns.add(togglColumn(context, preferences, snapshot.toggl()));
        }
        return columns;
    }

    private static String compactLabel(UsageData.Limit limit) {
        String display = limit.displayLabel();
        return switch (display.toUpperCase(Locale.ROOT)) {
            case "GEMINI 5H" -> "G 5H";
            case "GEMINI 7D" -> "G 7D";
            case "CLAUDE/GPT 5H" -> "C/G 5H";
            case "CLAUDE/GPT 7D" -> "C/G 7D";
            default -> display;
        };
    }

    private static Column togglColumn(Context context, WidgetPreferences preferences, UsageData.Toggl toggl) {
        String title = context.getString(R.string.toggl_track);
        if (preferences.hideEarnings()) {
            return new Column(title, null,
                    List.of(new Bar(null, context.getString(R.string.widget_earnings_hidden),
                            context.getString(R.string.toggl_earnings_hidden), "", 0, false)), 0);
        }

        NumberFormat currency = NumberFormat.getCurrencyInstance();
        currency.setCurrency(Currency.getInstance("CZK"));
        currency.setMaximumFractionDigits(0);
        String earned = currency.format(toggl.earnedCzk());
        double utilization = toggl.targetCzk() > 0 ? toggl.earnedCzk() / toggl.targetCzk() * 100 : 0;
        return new Column(title, null,
                List.of(new Bar(null, earned, earned, "", utilization, toggl.targetCzk() > 0)), 0);
    }

    static void render(Context context, RemoteViews widget, List<Column> columns, int widgetId, int capacity) {
        widget.removeAllViews(R.id.widget_columns);
        int shown = Math.min(capacity, columns.size());
        for (int i = 0; i < shown; i++) {
            Column column = columns.get(i);
            RemoteViews view = new RemoteViews(context.getPackageName(), R.layout.widget_column);
            String title = column.extraLimits() == 0 ? column.title()
                    : context.getString(R.string.widget_column_more, column.title(), column.extraLimits());
            view.setTextViewText(R.id.column_heading, title);
            view.setOnClickPendingIntent(R.id.column_heading, UsageWidget.tapIntent(context, widgetId, column.accountId(), null));
            for (Bar bar : column.bars()) {
                view.addView(R.id.column_bars, barView(context, widgetId, column.accountId(), bar));
            }
            widget.addView(R.id.widget_columns, view);
        }

        widget.setViewVisibility(R.id.widget_columns, shown == 0 ? View.GONE : View.VISIBLE);
        widget.setViewVisibility(R.id.widget_empty, shown == 0 ? View.VISIBLE : View.GONE);
        int hidden = columns.size() - shown;
        widget.setViewVisibility(R.id.widget_more, hidden == 0 ? View.GONE : View.VISIBLE);
        if (hidden > 0) {
            widget.setTextViewText(R.id.widget_more, context.getString(R.string.widget_more, hidden));
            widget.setContentDescription(R.id.widget_more,
                    context.getResources().getQuantityString(R.plurals.widget_more_description, hidden, hidden));
        }
    }

    private static RemoteViews barView(Context context, int widgetId, String accountId, Bar bar) {
        RemoteViews view = new RemoteViews(context.getPackageName(), R.layout.widget_bar);
        view.setTextViewText(R.id.bar_label, bar.title());
        view.setTextViewText(R.id.bar_value, bar.value());
        view.setContentDescription(R.id.bar_surface, bar.value().isEmpty() ? bar.description()
                : context.getString(R.string.limit_value, bar.description(), bar.value()));
        if (bar.showProgress()) {
            double usage = bar.utilization();
            int progressBar = usage >= 100 ? R.id.bar_red : usage >= 90 ? R.id.bar_purple
                    : usage >= 75 ? R.id.bar_orange : R.id.bar_green;
            view.setViewVisibility(progressBar, View.VISIBLE);
            view.setProgressBar(progressBar, 10_000, (int) Math.round(Math.max(0, Math.min(usage, 100)) * 100), false);
        }
        view.setOnClickPendingIntent(R.id.bar_surface, UsageWidget.tapIntent(context, widgetId, accountId, bar.key()));
        return view;
    }

    private WidgetStrip() {}
}
