package io.github.zrnik.aiusagewidget;

import android.content.Context;
import android.os.Build;
import android.util.TypedValue;
import android.view.View;
import android.widget.RemoteViews;

import java.math.RoundingMode;
import java.text.NumberFormat;
import java.time.Duration;
import java.time.Instant;
import java.time.temporal.ChronoUnit;
import java.util.ArrayList;
import java.util.Currency;
import java.util.List;

final class WidgetStrip {
    private static final Instant EARLIEST_RESET = Instant.EPOCH.plus(1, ChronoUnit.DAYS);
    private static final Currency CZK = Currency.getInstance("CZK");

    record Column(String accountId, List<Bar> bars, Integer widthPercent) {}
    record Bar(String key, String text, String description, double progress, int fillViewId) {}

    static List<Column> columns(Context context, WidgetPreferences preferences,
            WidgetSettings settings, UsageData.Snapshot snapshot) {
        List<Column> columns = new ArrayList<>();
        NumberFormat percent = NumberFormat.getPercentInstance();
        percent.setRoundingMode(RoundingMode.HALF_UP);
        Instant now = Instant.now();
        for (UsageData.Account account : snapshot.accounts()) {
            if (!settings.accountVisible(account)) {
                continue;
            }

            List<Bar> bars = new ArrayList<>();
            for (UsageData.Limit limit : account.limits()) {
                if (settings.limitVisible(account, limit)) {
                    String reset = resetTime(context, now, limit.resetsAt());
                    String text = join(context, percent.format(limit.utilization() / 100), reset);
                    String limitName = context.getString(R.string.limit_value, account.service().title, limit.displayLabel());
                    bars.add(new Bar(limit.label(), text, context.getString(R.string.limit_value, limitName, text),
                            limit.utilization(), limitFill(limit.utilization())));
                }
            }
            if (bars.isEmpty()) {
                if (!account.hasError() && !account.limits().isEmpty()) {
                    continue;
                }
                int label = account.hasError() ? R.string.widget_bar_short_error : R.string.widget_bar_empty;
                int message = account.hasError() ? R.string.account_error : R.string.no_limits;
                String description = context.getString(R.string.limit_value,
                        account.service().title, context.getString(message));
                bars.add(new Bar(null, context.getString(label), description, 0, 0));
            }
            columns.add(new Column(account.id(), bars, settings.columnWidthPercent(account.id())));
        }
        if (settings.togglVisible() && snapshot.toggl() != null) {
            columns.add(togglColumn(context, preferences.hideEarnings(), snapshot.toggl(),
                    settings.columnWidthPercent(WidgetSettings.TOGGL), percent));
        }
        return columns;
    }

    private static String resetTime(Context context, Instant now, Instant reset) {
        if (reset == null || !reset.isAfter(EARLIEST_RESET)) {
            return "";
        }
        if (!reset.isAfter(now)) {
            return context.getString(R.string.widget_bar_reset_now);
        }
        long minutes = Duration.between(now, reset).toMinutes();
        if (minutes < 60) {
            return context.getString(R.string.widget_bar_reset_minutes, minutes);
        }
        long hours = minutes / 60;
        if (hours < 24) {
            return context.getString(R.string.widget_bar_reset_hours, hours, minutes % 60);
        }
        return context.getString(R.string.widget_bar_reset_days, hours / 24, hours % 24);
    }

    private static int limitFill(double usage) {
        if (usage >= 100) {
            return R.id.bar_red;
        }
        if (usage >= 90) {
            return R.id.bar_purple;
        }
        return usage >= 75 ? R.id.bar_orange : R.id.bar_green;
    }

    private static Column togglColumn(Context context, boolean hideEarnings, UsageData.Toggl toggl,
            Integer width, NumberFormat percent) {
        List<Bar> bars = new ArrayList<>();
        boolean hasGoal = toggl.targetCzk() > 0;
        double monthlyProgress = progress(toggl.earnedCzk(), toggl.targetCzk());
        String monthlyValue = hasGoal ? percent.format(monthlyProgress / 100) : "";
        String monthlyText = monthlyValue;
        String monthlyDescription = monthlyValue;
        if (!hideEarnings) {
            NumberFormat currency = NumberFormat.getCurrencyInstance();
            currency.setCurrency(CZK);
            currency.setMinimumFractionDigits(0);
            currency.setMaximumFractionDigits(0);
            String earned = compactAmount(toggl.earnedCzk());
            monthlyText = join(context, monthlyValue, hasGoal
                    ? context.getString(R.string.widget_bar_toggl_amount_goal, earned, compactAmount(toggl.targetCzk()))
                    : context.getString(R.string.widget_bar_toggl_amount, earned));
            monthlyDescription = context.getString(R.string.toggl_earned, currency.format(toggl.earnedCzk()));
            if (hasGoal) {
                monthlyDescription = join(context, monthlyDescription, context.getString(R.string.toggl_target_progress,
                        currency.format(toggl.targetCzk()), monthlyValue));
            }
        }
        if (monthlyText.isEmpty()) {
            monthlyText = context.getString(R.string.widget_bar_empty);
        }
        String monthlyLabel = context.getString(R.string.widget_bar_toggl_month);
        monthlyDescription = monthlyDescription.isEmpty() ? monthlyLabel
                : context.getString(R.string.limit_value, monthlyLabel, monthlyDescription);
        bars.add(new Bar(null, monthlyText, monthlyDescription, monthlyProgress,
                monthlyProgress >= 100 ? R.id.bar_blue : R.id.bar_green));

        Double today = toggl.todayHours();
        Double dailyTarget = toggl.dailyTargetHours();
        if (today != null || dailyTarget != null) {
            String hours = today == null ? "" : formatHours(context, today);
            String need = dailyTarget == null ? "" : context.getString(R.string.widget_bar_daily_need,
                    formatHours(context, dailyTarget));
            double dailyProgress = today != null && dailyTarget != null ? progress(today, dailyTarget) : 0;
            int fill = dailyProgress >= 100 ? R.id.bar_blue : dailyProgress >= 50 ? R.id.bar_green : R.id.bar_orange;
            String text = join(context, hours, need);
            bars.add(new Bar(null, text,
                    context.getString(R.string.limit_value, context.getString(R.string.widget_bar_toggl_today), text),
                    dailyProgress, fill));
        }
        return new Column(null, bars, width);
    }

    private static double progress(double value, double target) {
        return target > 0 ? Math.max(0, Math.min(100, value / target * 100)) : 0;
    }

    private static String join(Context context, String first, String second) {
        if (first.isEmpty()) {
            return second;
        }
        return second.isEmpty() ? first : context.getString(R.string.widget_bar_text, first, second);
    }

    private static String compactAmount(double amount) {
        double absolute = Math.abs(amount);
        if (absolute >= 1_000_000) {
            return decimal(amount / 1_000_000, 1) + "M";
        }
        if (absolute >= 1_000) {
            return decimal(amount / 1_000, absolute >= 10_000 ? 0 : 1) + "k";
        }
        return decimal(amount, 0);
    }

    private static String formatHours(Context context, double hours) {
        return context.getString(R.string.widget_bar_hours, decimal(hours, 1));
    }

    private static String decimal(double number, int fractionDigits) {
        NumberFormat format = NumberFormat.getNumberInstance();
        format.setGroupingUsed(false);
        format.setMaximumFractionDigits(fractionDigits);
        format.setRoundingMode(RoundingMode.HALF_UP);
        return format.format(number);
    }

    static boolean hasCustomWidths(List<Column> columns, int capacity) {
        return columns.subList(0, Math.min(capacity, columns.size())).stream()
                .anyMatch(column -> column.widthPercent() != null);
    }

    static void render(Context context, RemoteViews widget, List<Column> columns, int widgetId, int capacity,
            float launcherWidth) {
        widget.removeAllViews(R.id.widget_columns);
        int shown = Math.min(capacity, columns.size());
        int hidden = columns.size() - shown;
        List<Column> strip = columns.subList(0, shown);
        int[] widths = launcherWidth > 0 && shown > 0 ? columnWidths(context, strip, hidden, launcherWidth) : null;
        for (int i = 0; i < shown; i++) {
            Column column = strip.get(i);
            RemoteViews view = new RemoteViews(context.getPackageName(), R.layout.widget_column);
            if (widths != null && Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                view.setViewLayoutWidth(R.id.column_bars, widths[i], TypedValue.COMPLEX_UNIT_PX);
            }
            for (Bar bar : column.bars()) {
                view.addView(R.id.column_bars, barView(context, widgetId, column.accountId(), bar));
            }
            widget.addView(R.id.widget_columns, view);
        }

        widget.setViewVisibility(R.id.widget_columns, shown == 0 ? View.GONE : View.VISIBLE);
        widget.setViewVisibility(R.id.widget_empty, shown == 0 ? View.VISIBLE : View.GONE);
        widget.setViewVisibility(R.id.widget_more, hidden == 0 ? View.GONE : View.VISIBLE);
        if (hidden > 0) {
            widget.setTextViewText(R.id.widget_more, context.getString(R.string.widget_more, hidden));
            widget.setContentDescription(R.id.widget_more,
                    context.getResources().getQuantityString(R.plurals.widget_more_description, hidden, hidden));
        }
    }

    private static int[] columnWidths(Context context, List<Column> columns, int hidden, float launcherWidth) {
        var resources = context.getResources();
        int width = Math.round(launcherWidth * resources.getDisplayMetrics().density)
                - 2 * resources.getDimensionPixelSize(R.dimen.widget_inset);
        if (hidden > 0) {
            width -= resources.getDimensionPixelSize(R.dimen.widget_overflow_width);
        }
        if (width <= 0) {
            return null;
        }

        int customTotal = 0;
        int automatic = 0;
        for (Column column : columns) {
            if (column.widthPercent() == null) {
                automatic++;
            } else {
                customTotal += column.widthPercent();
            }
        }
        double autoWeight = automatic > 0 && customTotal < 100
                ? (100d - customTotal) / automatic : 100d / columns.size();
        double total = customTotal + automatic * autoWeight;

        int[] widths = new int[columns.size()];
        double allocated = 0;
        int trailingEdge = 0;
        for (int i = 0; i < columns.size(); i++) {
            Integer custom = columns.get(i).widthPercent();
            allocated += custom == null ? autoWeight : custom;
            int nextEdge = (int) Math.round(width * allocated / total);
            widths[i] = nextEdge - trailingEdge;
            trailingEdge = nextEdge;
        }
        return widths;
    }

    private static RemoteViews barView(Context context, int widgetId, String accountId, Bar bar) {
        RemoteViews view = new RemoteViews(context.getPackageName(), R.layout.widget_bar);
        view.setTextViewText(R.id.bar_text, bar.text());
        view.setContentDescription(R.id.bar_surface, bar.description());
        if (bar.fillViewId() != 0) {
            view.setViewVisibility(bar.fillViewId(), View.VISIBLE);
            view.setProgressBar(bar.fillViewId(), 10_000, (int) Math.round(bar.progress() * 100), false);
        }
        view.setOnClickPendingIntent(R.id.bar_surface, UsageWidget.tapIntent(context, widgetId, accountId, bar.key()));
        return view;
    }

    private WidgetStrip() {}
}
