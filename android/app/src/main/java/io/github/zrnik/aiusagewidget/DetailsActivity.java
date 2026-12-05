package io.github.zrnik.aiusagewidget;

import android.app.Activity;
import android.appwidget.AppWidgetManager;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Insets;
import android.graphics.Rect;
import android.graphics.Typeface;
import android.os.Build;
import android.os.Bundle;
import android.text.format.DateUtils;
import android.view.View;
import android.view.ViewGroup;
import android.view.ViewTreeObserver;
import android.view.WindowInsets;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.text.NumberFormat;
import java.time.Duration;
import java.time.Instant;
import java.time.LocalDate;
import java.time.ZoneId;
import java.time.ZonedDateTime;
import java.time.temporal.ChronoUnit;
import java.util.ArrayList;
import java.util.Currency;
import java.util.List;
import java.util.Locale;
import java.util.function.DoubleFunction;
import java.util.function.DoubleUnaryOperator;

public final class DetailsActivity extends Activity {
    static final String EXTRA_ACCOUNT_ID = "account_id";
    static final String EXTRA_LIMIT_KEY = "limit_key";
    private static final String SCROLL_STATE = "scroll_y";
    private static final Instant EARLIEST_RESET = Instant.EPOCH.plus(1, ChronoUnit.DAYS);
    private static final int SHORT_DATE = DateUtils.FORMAT_SHOW_DATE | DateUtils.FORMAT_ABBREV_MONTH
            | DateUtils.FORMAT_NO_YEAR;
    private static final int PACE_GREEN = 0xff81c784;
    private static final int PACE_ORANGE = 0xffffb74d;
    private static final int PACE_RED = 0xffff8a80;
    private static final int PACE_BLUE = 0xff81d4fa;

    private WidgetPreferences preferences;
    private WidgetSettings widgetSettings;
    private ScrollView scroll;
    private LinearLayout body;
    private Button refresh;
    private TextView status;
    private String selectedAccount;
    private String selectedLimit;
    private ViewTreeObserver.OnPreDrawListener pendingScroll;
    private int scrollY;
    private final Runnable render = () -> renderBody(scroll.getScrollY());
    private final SharedPreferences.OnSharedPreferenceChangeListener refreshListener = (storage, key) -> {
        renderStatus();
        if (!WidgetPreferences.ERROR.equals(key)) {
            body.removeCallbacks(render);
            body.post(render);
        }
    };

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        preferences = new WidgetPreferences(this);
        loadWidgetSettings(getIntent());
        scroll = new ScrollView(this);
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            scroll.setOnApplyWindowInsetsListener((view, windowInsets) -> {
                Insets insets = windowInsets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                view.setPadding(insets.left, insets.top, insets.right, insets.bottom);
                return windowInsets;
            });
        } else {
            scroll.setFitsSystemWindows(true);
        }

        LinearLayout content = verticalLayout();
        content.setPadding(dp(20), dp(12), dp(20), dp(24));
        scroll.addView(content);
        setContentView(scroll);

        addHeading(content, getString(R.string.details_title), 26, 0);
        status = new TextView(this);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        content.addView(status);

        LinearLayout actions = new LinearLayout(this);
        actions.setOrientation(LinearLayout.HORIZONTAL);
        actions.setBaselineAligned(false);
        content.addView(actions);
        refresh = new Button(this);
        refresh.setText(R.string.refresh);
        refresh.setOnClickListener(view -> requestRefresh());
        actions.addView(refresh, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));
        Button settings = new Button(this);
        settings.setText(R.string.open_settings);
        settings.setOnClickListener(view -> startActivity(new Intent(this, MainActivity.class)));
        actions.addView(settings, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));

        body = verticalLayout();
        content.addView(body);

        if (state == null) {
            selectFromIntent(getIntent());
        } else {
            selectedAccount = state.getString(EXTRA_ACCOUNT_ID);
            selectedLimit = state.getString(EXTRA_LIMIT_KEY);
            scrollY = state.getInt(SCROLL_STATE);
        }
    }

    @Override
    protected void onStart() {
        super.onStart();
        preferences.storage.registerOnSharedPreferenceChangeListener(refreshListener);
        renderStatus();
        renderBody(scrollY);
    }

    @Override
    protected void onStop() {
        preferences.storage.unregisterOnSharedPreferenceChangeListener(refreshListener);
        body.removeCallbacks(render);
        cancelPendingScroll();
        scrollY = scroll.getScrollY();
        super.onStop();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        loadWidgetSettings(intent);
        selectFromIntent(intent);
        scrollY = 0;
        renderStatus();
        renderBody(0);
    }

    @Override
    protected void onSaveInstanceState(Bundle state) {
        state.putString(EXTRA_ACCOUNT_ID, selectedAccount);
        state.putString(EXTRA_LIMIT_KEY, selectedLimit);
        state.putInt(SCROLL_STATE, scroll.getScrollY());
        super.onSaveInstanceState(state);
    }

    private void selectFromIntent(Intent intent) {
        selectedAccount = intent.getStringExtra(EXTRA_ACCOUNT_ID);
        selectedLimit = intent.getStringExtra(EXTRA_LIMIT_KEY);
    }

    private void loadWidgetSettings(Intent intent) {
        int widgetId = intent.getIntExtra(AppWidgetManager.EXTRA_APPWIDGET_ID,
                AppWidgetManager.INVALID_APPWIDGET_ID);
        widgetSettings = new WidgetSettings(this, widgetId);
    }

    private void requestRefresh() {
        if (preferences.connection().isConfigured()) {
            boolean queued = RefreshJob.schedule(this, true);
            Toast.makeText(this, queued ? R.string.refresh_requested : R.string.refresh_failed,
                    Toast.LENGTH_SHORT).show();
        }
    }

    private void renderStatus() {
        boolean configured = preferences.connection().isConfigured();
        String message = UsageWidget.status(this, preferences);
        status.setText(message.isEmpty()
                ? getString(configured ? R.string.waiting_for_usage : R.string.setup_required) : message);
        refresh.setEnabled(configured);
    }

    private void renderBody(int previousScroll) {
        UsageData.Snapshot snapshot = preferences.snapshotWithHistory();
        long updatedAt = preferences.storage.getLong(WidgetPreferences.UPDATED_AT, 0);
        Instant end = updatedAt > 0 ? Instant.ofEpochMilli(updatedAt) : Instant.now();
        body.removeAllViews();

        if (widgetSettings.togglVisible() && snapshot.toggl() != null) {
            addToggl(snapshot.toggl(), end);
        }

        View selection = null;
        int accountNumber = 0;
        for (UsageData.Account account : snapshot.accounts()) {
            if (!widgetSettings.accountVisible(account)) {
                continue;
            }

            List<UsageData.Limit> limits = new ArrayList<>();
            for (UsageData.Limit limit : account.limits()) {
                if (widgetSettings.limitVisible(account, limit)) {
                    limits.add(limit);
                }
            }
            if (limits.isEmpty() && !account.limits().isEmpty() && !account.hasError()) {
                continue;
            }

            View heading = addHeading(body,
                    getString(R.string.provider_account_heading, account.service().title, ++accountNumber), 19, 20);
            boolean accountSelected = account.id().equals(selectedAccount);
            if (accountSelected && selectedLimit == null) {
                selection = heading;
            }
            if (account.hasError()) {
                addText(R.string.account_error);
            } else if (account.limits().isEmpty()) {
                addText(R.string.no_limits);
            }
            for (UsageData.Limit limit : limits) {
                View limitHeading = addLimit(account, limit, end);
                if (accountSelected && limit.label().equals(selectedLimit)) {
                    selection = limitHeading;
                }
            }
        }

        if (body.getChildCount() == 0 && preferences.storage.contains(WidgetPreferences.SNAPSHOT)) {
            addText(R.string.no_visible_limits);
        }
        restoreScrollAfterLayout(selection, previousScroll);
    }

    private View addLimit(UsageData.Account account, UsageData.Limit limit, Instant end) {
        String title = getString(R.string.limit_value, limit.displayLabel(), percent(limit.utilization()));
        View heading = addHeading(body, title, 16, 10);
        addProgress(limit.utilization());

        if (limit.resetsAt() != null && limit.resetsAt().isAfter(EARLIEST_RESET)) {
            String reset = DateUtils.formatDateTime(this, limit.resetsAt().toEpochMilli(),
                    SHORT_DATE | DateUtils.FORMAT_SHOW_TIME);
            addText(getString(R.string.limit_resets, reset));
        }

        String label = limit.label().toLowerCase(Locale.ROOT);
        int hours = label.contains("5h") ? 48 : label.contains("review") ? 168 : 336;
        String historyTitle = getString(R.string.limit_history, hours == 48
                ? getString(R.string.history_hours, hours) : getString(R.string.history_days, hours / 24));
        addText(historyTitle);

        Duration duration = Duration.ofHours(hours);
        Instant start = end.minus(duration);
        List<UsageChart.Point> points = new ArrayList<>();
        Instant previousTime = null;
        double previousValue = 0;
        double peak = 0;
        for (UsageData.Sample sample : account.history()) {
            Double value = sample.limits().get(limit.label());
            Instant time = sample.timestamp();
            if (value == null || time.isBefore(start) || time.isAfter(end)) {
                continue;
            }

            if (previousTime != null && Duration.between(previousTime, time).toHours() >= 2) {
                double position = Duration.between(start, time.minusSeconds(1)).toMillis()
                        / (double) duration.toMillis();
                points.add(new UsageChart.Point(position, previousValue));
            }
            double position = Duration.between(start, time).toMillis() / (double) duration.toMillis();
            points.add(new UsageChart.Point(position, value));
            peak = Math.max(peak, value);
            previousTime = time;
            previousValue = value;
        }

        if (points.isEmpty()) {
            addText(R.string.history_unavailable);
        } else {
            String description = getString(R.string.limit_history_description, limit.displayLabel(), historyTitle,
                    percent(points.get(0).value()), percent(previousValue), percent(peak));
            addChart(points, 0, Math.max(100, peak), 0, true, this::percent, shortDate(start), shortDate(end),
                    description);
        }
        return heading;
    }

    private void addToggl(UsageData.Toggl toggl, Instant updatedAt) {
        addHeading(body, getString(R.string.toggl_track), 19, 14);
        boolean hideEarnings = preferences.hideEarnings();
        NumberFormat currency = NumberFormat.getCurrencyInstance();
        currency.setCurrency(Currency.getInstance("CZK"));
        currency.setMinimumFractionDigits(0);
        currency.setMaximumFractionDigits(0);
        String mask = getString(R.string.toggl_amount_hidden);
        DoubleFunction<String> amount = hideEarnings ? ignored -> mask : currency::format;
        String earned = amount.apply(toggl.earnedCzk());
        if (!hideEarnings) {
            addText(getString(R.string.toggl_earned, earned));
        }
        if (toggl.targetCzk() > 0) {
            double progress = toggl.earnedCzk() / toggl.targetCzk() * 100;
            String progressText = percent(Math.max(0, Math.min(100, progress)));
            addText(hideEarnings
                    ? getString(R.string.toggl_progress_hidden, mask, progressText)
                    : getString(R.string.toggl_target_progress, amount.apply(toggl.targetCzk()), progressText));
            addProgress(progress);
        } else {
            addText(R.string.toggl_no_target);
        }

        addTogglDetails(toggl, amount);
        addTogglChart(toggl, updatedAt, hideEarnings, amount);
    }

    private void addTogglDetails(UsageData.Toggl toggl, DoubleFunction<String> amount) {
        NumberFormat number = NumberFormat.getNumberInstance();
        number.setMaximumFractionDigits(1);
        if (toggl.todayHours() != null) {
            addText(getString(R.string.toggl_today_hours, number.format(toggl.todayHours())));
        }
        UsageData.TogglDetails details = toggl.details();
        boolean targetReached = toggl.targetCzk() > 0 && toggl.earnedCzk() >= toggl.targetCzk();
        if (details == null) {
            if (targetReached) {
                addText(getString(R.string.toggl_target_reached)).setTextColor(PACE_BLUE);
            } else if (toggl.dailyTargetHours() != null && toggl.dailyTargetHours() > 0) {
                String need = getString(R.string.toggl_need_workdays, number.format(toggl.dailyTargetHours()));
                addText(need).setTextColor(togglPaceColor(toggl.dailyTargetHours()));
            }
            return;
        }

        if (details.expectedCzk() != null) {
            addText(getString(R.string.toggl_plan, amount.apply(toggl.earnedCzk()), amount.apply(details.expectedCzk())));
            double delta = toggl.earnedCzk() - details.expectedCzk();
            if (details.deltaDays() != null && Double.isFinite(delta)) {
                String days = (details.deltaDays() >= 0 ? "+" : "") + number.format(details.deltaDays());
                int color = details.deltaDays() >= 0 ? PACE_GREEN : details.deltaDays() > -1 ? PACE_ORANGE : PACE_RED;
                addText(getString(R.string.toggl_delta, amount.apply(delta), days)).setTextColor(color);
            }
        }

        if (details.remainingWorkdays() != null) {
            int days = details.remainingWorkdays();
            double dailyAmount = days > 0 ? Math.max(0, toggl.targetCzk() - toggl.earnedCzk()) / days : 0;
            String remaining = getResources().getQuantityString(R.plurals.toggl_remaining_workdays, days, days);
            addText(days > 0 && toggl.targetCzk() > 0 && Double.isFinite(dailyAmount)
                    ? getString(R.string.toggl_remaining_daily_amount, remaining, amount.apply(dailyAmount))
                    : remaining);
        }
        if (targetReached) {
            addText(getString(R.string.toggl_target_reached)).setTextColor(PACE_BLUE);
        } else {
            if (details.requiredWorkdayHours() != null && details.requiredWorkdayHours() > 0) {
                double hours = details.requiredWorkdayHours();
                addText(getString(R.string.toggl_need_workdays, number.format(hours))).setTextColor(togglPaceColor(hours));
            }
            if (details.requiredCalendarHours() != null && details.requiredCalendarHours() > 0
                    && details.remainingCalendarDays() != null) {
                int days = details.remainingCalendarDays();
                double hours = details.requiredCalendarHours();
                addText(getResources().getQuantityString(R.plurals.toggl_need_calendar_days,
                        days, number.format(hours), days)).setTextColor(togglPaceColor(hours));
            }
        }
        if (!details.projects().isEmpty()) {
            addHeading(body, getString(R.string.toggl_projects), 16, 10);
            for (UsageData.TogglProject project : details.projects()) {
                String name = project.clientName().isEmpty()
                        ? project.name() : getString(R.string.toggl_project_client, project.clientName(), project.name());
                addText(getString(R.string.toggl_project_hours, name, number.format(project.hours())));
            }
        }
    }

    private static int togglPaceColor(double hours) {
        return hours <= 8 ? PACE_GREEN : hours <= 10 ? PACE_ORANGE : PACE_RED;
    }

    private void addTogglChart(UsageData.Toggl toggl, Instant updatedAt, boolean hideEarnings,
                               DoubleFunction<String> amount) {
        addHeading(body, getString(hideEarnings ? R.string.toggl_month_progress : R.string.toggl_month_history),
                16, 10);
        double targetCzk = toggl.targetCzk();
        DoubleUnaryOperator chartValue = hideEarnings ? value -> value / targetCzk * 100 : value -> value;
        double earned = chartValue.applyAsDouble(toggl.earnedCzk());
        if (toggl.monthStart() == null || toggl.dailyBreakdown().isEmpty()
                || (hideEarnings && targetCzk <= 0) || !Double.isFinite(earned)) {
            addText(R.string.history_unavailable);
            return;
        }

        LocalDate start = toggl.monthStart();
        LocalDate end = start.plusMonths(1);
        ZoneId zone = ZoneId.systemDefault();
        ZonedDateTime updated = updatedAt.atZone(zone);
        long totalDays = ChronoUnit.DAYS.between(start, end);
        double updatedDay = ChronoUnit.DAYS.between(start, updated.toLocalDate())
                + updated.toLocalTime().toSecondOfDay() / 86_400d;
        updatedDay = Math.max(0, Math.min(totalDays, updatedDay));
        List<UsageChart.Point> points = new ArrayList<>();
        points.add(new UsageChart.Point(0, 0));
        double cumulative = 0;
        double previousValue = 0;
        double target = hideEarnings ? 100 : targetCzk;
        double min = Math.min(0, earned);
        double max = Math.max(1, Math.max(target, earned));
        for (UsageData.DayEarnings day : toggl.dailyBreakdown()) {
            long offset = ChronoUnit.DAYS.between(start, day.date());
            if (offset > updatedDay) {
                break;
            }
            double total = cumulative + day.earnedCzk();
            double value = chartValue.applyAsDouble(total);
            if (!Double.isFinite(value)) {
                continue;
            }
            points.add(new UsageChart.Point(offset / (double) totalDays, previousValue));
            cumulative = total;
            previousValue = value;
            min = Math.min(min, value);
            max = Math.max(max, value);
            points.add(new UsageChart.Point(Math.min(updatedDay, offset + 1) / totalDays, value));
        }
        points.add(new UsageChart.Point(updatedDay / totalDays, earned));
        String description;
        if (hideEarnings) {
            description = getString(R.string.toggl_progress_history_description, percent(earned));
        } else if (target > 0) {
            description = getString(R.string.toggl_history_goal_description, amount.apply(earned), amount.apply(target));
        } else {
            description = getString(R.string.toggl_history_description, amount.apply(earned));
        }
        addChart(points, min, max, target, false, hideEarnings ? this::percent : amount,
                shortDate(start.atStartOfDay(zone).toInstant()), shortDate(end.atStartOfDay(zone).toInstant()),
                description);
    }

    private String percent(double value) {
        NumberFormat format = NumberFormat.getPercentInstance();
        format.setMaximumFractionDigits(1);
        return format.format(value / 100);
    }

    private String shortDate(Instant date) {
        return DateUtils.formatDateTime(this, date.toEpochMilli(), SHORT_DATE);
    }

    private void addChart(List<UsageChart.Point> points, double min, double max, double target, boolean percent,
                          DoubleFunction<String> formatter, String start, String end, String description) {
        UsageChart chart = new UsageChart(this, points, min, max, target, percent, formatter, start, end);
        chart.setContentDescription(description);
        body.addView(chart, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(115)));
    }

    private void addProgress(double percent) {
        ProgressBar progress = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        progress.setMax(1_000);
        progress.setProgress((int) Math.round(Math.max(0, Math.min(100, percent)) * 10));
        progress.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        body.addView(progress);
    }

    private void restoreScrollAfterLayout(View anchor, int previousScroll) {
        cancelPendingScroll();
        pendingScroll = () -> {
            cancelPendingScroll();
            if (anchor == null) {
                scroll.scrollTo(0, previousScroll);
            } else {
                Rect bounds = new Rect();
                anchor.getDrawingRect(bounds);
                scroll.offsetDescendantRectToMyCoords(anchor, bounds);
                scroll.scrollTo(0, bounds.top - scroll.getPaddingTop() - dp(8));
                selectedAccount = null;
                selectedLimit = null;
            }
            return true;
        };
        scroll.getViewTreeObserver().addOnPreDrawListener(pendingScroll);
    }

    private void cancelPendingScroll() {
        if (pendingScroll != null) {
            scroll.getViewTreeObserver().removeOnPreDrawListener(pendingScroll);
            pendingScroll = null;
        }
    }

    private LinearLayout verticalLayout() {
        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.VERTICAL);
        return layout;
    }

    private View addHeading(LinearLayout layout, String title, int size, int topPadding) {
        TextView heading = new TextView(this);
        heading.setText(title);
        heading.setTextSize(size);
        heading.setTypeface(null, Typeface.BOLD);
        heading.setPadding(0, dp(topPadding), 0, dp(4));
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            heading.setAccessibilityHeading(true);
        }
        layout.addView(heading);
        return heading;
    }

    private void addText(int resourceId) {
        addText(getString(resourceId));
    }

    private TextView addText(String value) {
        TextView text = new TextView(this);
        text.setText(value);
        body.addView(text);
        return text;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }
}
