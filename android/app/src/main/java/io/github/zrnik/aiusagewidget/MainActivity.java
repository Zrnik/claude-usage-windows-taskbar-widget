package io.github.zrnik.aiusagewidget;

import android.app.Activity;
import android.app.AlertDialog;
import android.appwidget.AppWidgetManager;
import android.content.SharedPreferences;
import android.graphics.Insets;
import android.graphics.Typeface;
import android.os.Build;
import android.os.Bundle;
import android.text.InputType;
import android.view.View;
import android.view.WindowInsets;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Switch;
import android.widget.TextView;
import android.widget.Toast;

import java.util.List;

import io.github.zrnik.aiusagewidget.update.ApkUpdater;

public final class MainActivity extends Activity {
    private WidgetPreferences preferences;
    private LinearLayout limitList;
    private TextView status;
    private EditText endpoint;
    private EditText token;
    private final SharedPreferences.OnSharedPreferenceChangeListener refreshListener = (storage, key) -> {
        if (WidgetPreferences.SNAPSHOT.equals(key)) {
            showLimits();
        }
        if (WidgetPreferences.UPDATED_AT.equals(key) || WidgetPreferences.ERROR.equals(key)) {
            showStatus();
        }
    };

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        preferences = new WidgetPreferences(this);

        ScrollView scroll = new ScrollView(this);
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            scroll.setOnApplyWindowInsetsListener((view, windowInsets) -> {
                Insets insets = windowInsets.getInsets(WindowInsets.Type.systemBars()
                        | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
                view.setPadding(insets.left, insets.top, insets.right, insets.bottom);
                return windowInsets;
            });
        } else {
            scroll.setFitsSystemWindows(true);
        }
        LinearLayout content = verticalLayout();
        content.setPadding(dp(20), dp(12), dp(20), dp(24));
        content.setFocusableInTouchMode(true);
        scroll.addView(content);
        setContentView(scroll);

        TextView title = new TextView(this);
        title.setText(R.string.app_name);
        title.setTextSize(26);
        title.setTypeface(null, Typeface.BOLD);
        content.addView(title);

        addHeading(content, R.string.connection_heading);
        WidgetPreferences.Connection connection = preferences.connection();
        endpoint = addField(content, R.string.daemon_url, R.string.daemon_url_hint,
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI, connection.endpoint());
        token = addField(content, R.string.daemon_token, R.string.daemon_token_hint,
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD, connection.token());

        Button save = new Button(this);
        save.setText(R.string.save_refresh);
        save.setOnClickListener(view -> saveConnection());
        content.addView(save);
        status = new TextView(this);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        content.addView(status);

        AppWidgetManager manager = getSystemService(AppWidgetManager.class);
        if (manager.isRequestPinAppWidgetSupported()) {
            Button pin = new Button(this);
            pin.setText(R.string.pin_widget);
            pin.setOnClickListener(view -> chooseWidgetSize(manager));
            content.addView(pin);
        }

        addHeading(content, R.string.display_heading);
        Switch hideEarnings = new Switch(this);
        hideEarnings.setText(R.string.hide_earnings);
        hideEarnings.setChecked(preferences.hideEarnings());
        hideEarnings.setOnCheckedChangeListener((button, checked) -> {
            preferences.setHideEarnings(checked);
            UsageWidget.updateAll(this);
        });
        content.addView(hideEarnings);
        TextView hideEarningsHelp = new TextView(this);
        hideEarningsHelp.setText(R.string.hide_earnings_help);
        content.addView(hideEarningsHelp);

        addHeading(content, R.string.services_heading);
        for (UsageData.Service service : UsageData.Service.values()) {
            CheckBox visible = new CheckBox(this);
            visible.setText(service.title);
            visible.setChecked(preferences.serviceVisible(service));
            visible.setOnCheckedChangeListener((button, checked) -> {
                preferences.setServiceVisible(service, checked);
                UsageWidget.updateAll(this);
            });
            content.addView(visible);
        }
        CheckBox togglVisible = new CheckBox(this);
        togglVisible.setText(R.string.toggl_track);
        togglVisible.setChecked(preferences.togglVisible());
        togglVisible.setOnCheckedChangeListener((button, checked) -> {
            preferences.setTogglVisible(checked);
            UsageWidget.updateAll(this);
        });
        content.addView(togglVisible);

        addHeading(content, R.string.limits_heading);
        limitList = verticalLayout();
        content.addView(limitList);
        ApkUpdater.addSettings(this, content);
    }

    @Override
    protected void onStart() {
        super.onStart();
        RefreshJob.syncPeriodicSchedule(this);
        preferences.storage.registerOnSharedPreferenceChangeListener(refreshListener);
        showLimits();
        showStatus();
    }

    @Override
    protected void onResume() {
        super.onResume();
        ApkUpdater.onAppStart(this);
    }

    @Override
    protected void onPause() {
        ApkUpdater.onAppStop(this);
        super.onPause();
    }

    @Override
    protected void onStop() {
        preferences.storage.unregisterOnSharedPreferenceChangeListener(refreshListener);
        super.onStop();
    }

    private void chooseWidgetSize(AppWidgetManager manager) {
        UsageWidget.Size[] sizes = UsageWidget.Size.values();
        String[] labels = new String[sizes.length];
        for (int i = 0; i < sizes.length; i++) {
            labels[i] = getString(sizes[i].title);
        }
        new AlertDialog.Builder(this)
                .setTitle(R.string.pin_widget)
                .setItems(labels, (dialog, index) ->
                        manager.requestPinAppWidget(sizes[index].component(this), null, null))
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private void saveConnection() {
        String url = endpoint.getText().toString().trim();
        String bearer = token.getText().toString().trim();
        if (!url.isEmpty() || !bearer.isEmpty()) {
            if (!WidgetPreferences.validEndpoint(url)) {
                endpoint.setError(getString(R.string.connection_url_error));
                endpoint.requestFocus();
                return;
            }
            if (!WidgetPreferences.validToken(bearer)) {
                token.setError(getString(R.string.connection_token_error));
                token.requestFocus();
                return;
            }
        }
        preferences.saveConnection(url, bearer);
        RefreshJob.syncPeriodicSchedule(this);
        endpoint.clearFocus();
        token.clearFocus();
        UsageWidget.updateAll(this);
        showLimits();
        showStatus();
        if (!url.isEmpty()) {
            boolean queued = RefreshJob.schedule(this, true);
            Toast.makeText(this, queued ? R.string.refresh_requested : R.string.refresh_failed, Toast.LENGTH_SHORT)
                    .show();
        }
    }

    private void showStatus() {
        String message = UsageWidget.status(this, preferences);
        if (message.isEmpty()) {
            message = getString(preferences.connection().isConfigured()
                    ? R.string.waiting_for_usage : R.string.setup_required);
        }
        status.setText(message);
    }

    private void showLimits() {
        limitList.removeAllViews();
        List<UsageData.Account> accounts = preferences.snapshot().accounts();
        boolean visibleOptions = false;
        for (int i = 0; i < accounts.size(); i++) {
            UsageData.Account account = accounts.get(i);
            if (account.limits().isEmpty()) {
                continue;
            }

            visibleOptions = true;
            TextView accountName = new TextView(this);
            accountName.setText(getString(R.string.provider_account_heading, account.service().title, i + 1));
            accountName.setPadding(0, dp(8), 0, 0);
            limitList.addView(accountName);
            for (UsageData.Limit limit : account.limits()) {
                CheckBox visible = new CheckBox(this);
                visible.setText(limit.displayLabel());
                visible.setChecked(preferences.limitVisible(account, limit));
                visible.setOnCheckedChangeListener((button, checked) -> {
                    preferences.setLimitVisible(account, limit, checked);
                    UsageWidget.updateAll(this);
                });
                limitList.addView(visible);
            }
        }

        if (!visibleOptions) {
            TextView hint = new TextView(this);
            hint.setText(preferences.storage.contains(WidgetPreferences.SNAPSHOT)
                    ? R.string.no_limits : R.string.limits_waiting);
            limitList.addView(hint);
        }
    }

    private LinearLayout verticalLayout() {
        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.VERTICAL);
        return layout;
    }

    private void addHeading(LinearLayout layout, int label) {
        TextView heading = new TextView(this);
        heading.setText(label);
        heading.setTextSize(19);
        heading.setTypeface(null, Typeface.BOLD);
        heading.setPadding(0, dp(20), 0, dp(4));
        layout.addView(heading);
    }

    private EditText addField(LinearLayout layout, int label, int hint, int inputType, String value) {
        EditText field = new EditText(this);
        field.setId(View.generateViewId());
        field.setInputType(inputType);
        field.setSingleLine(true);
        field.setSaveEnabled(false);
        field.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        field.setHint(hint);
        field.setText(value);
        TextView fieldName = new TextView(this);
        fieldName.setText(label);
        fieldName.setLabelFor(field.getId());
        layout.addView(fieldName);
        layout.addView(field);
        return field;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }
}
