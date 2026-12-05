package io.github.zrnik.aiusagewidget;

import android.app.Activity;
import android.app.AlertDialog;
import android.appwidget.AppWidgetManager;
import android.appwidget.AppWidgetProviderInfo;
import android.content.Intent;
import android.graphics.Typeface;
import android.os.Build;
import android.os.Bundle;
import android.text.InputType;
import android.view.View;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

public final class WidgetSettingsActivity extends Activity {
    private static final String VISIBILITY_DRAFT = "visibility";
    private static final String WIDTH_DRAFT = "width";

    private record WidthField(EditText view, String savedWidth) {}

    private final Map<String, WidthField> widthFields = new LinkedHashMap<>();
    private final Bundle visibilityDraft = new Bundle();
    private final Bundle widthDraft = new Bundle();
    private int widgetId;
    private WidgetSettings settings;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        widgetId = getIntent().getIntExtra(AppWidgetManager.EXTRA_APPWIDGET_ID,
                AppWidgetManager.INVALID_APPWIDGET_ID);
        setResult(RESULT_CANCELED, resultIntent());
        UsageWidget.Size size = widgetSize();
        if (!AppWidgetManager.ACTION_APPWIDGET_CONFIGURE.equals(getIntent().getAction()) || size == null) {
            finish();
            return;
        }

        if (state != null && state.getBundle(VISIBILITY_DRAFT) != null) {
            visibilityDraft.putAll(state.getBundle(VISIBILITY_DRAFT));
            widthDraft.putAll(state.getBundle(WIDTH_DRAFT));
        }
        settings = new WidgetSettings(this, widgetId);

        ScrollView scroll = new ScrollView(this);
        MainActivity.applyScrollInsets(scroll);
        LinearLayout content = new LinearLayout(this);
        content.setOrientation(LinearLayout.VERTICAL);
        content.setPadding(dp(20), dp(12), dp(20), dp(24));
        content.setFocusableInTouchMode(true);
        scroll.addView(content);
        setContentView(scroll);

        TextView title = new TextView(this);
        title.setText(getString(R.string.widget_instance, getString(size.title), widgetId));
        title.setTextSize(26);
        title.setTypeface(null, Typeface.BOLD);
        content.addView(title);
        addText(content, getResources().getQuantityString(
                R.plurals.widget_selection_help, size.columns, size.columns));

        boolean customWidths = Build.VERSION.SDK_INT >= Build.VERSION_CODES.S;
        addText(content, customWidths ? getString(R.string.widget_width_help,
                WidgetSettings.MIN_WIDTH_PERCENT, WidgetSettings.MAX_WIDTH_PERCENT)
                : getString(R.string.widget_width_unavailable));

        List<UsageData.Account> accounts = new WidgetPreferences(this).snapshot().accounts();
        if (accounts.isEmpty()) {
            addText(content, getString(R.string.widget_settings_no_accounts));
        }
        for (int i = 0; i < accounts.size(); i++) {
            UsageData.Account account = accounts.get(i);
            String name = getString(R.string.provider_account_heading, account.service().title, i + 1);
            addVisibility(content, name, WidgetSettings.accountKey(account), settings.accountVisible(account), true);
            for (UsageData.Limit limit : account.limits()) {
                addVisibility(content, limit.displayLabel(), WidgetPreferences.limitKey(account, limit),
                        settings.limitVisible(account, limit), false);
            }
            if (customWidths) {
                addWidth(content, account.id(), name);
            }
        }

        String toggl = getString(R.string.toggl_track);
        addVisibility(content, toggl, WidgetSettings.TOGGL, settings.togglVisible(), true);
        if (customWidths) {
            addWidth(content, WidgetSettings.TOGGL, toggl);
        }
        addButton(content, R.string.save_widget, this::save);
        if (settings.hasOverrides()) {
            addButton(content, R.string.reset_widget, this::confirmReset);
        }
        addButton(content, android.R.string.cancel, this::finish);
    }

    @Override
    protected void onSaveInstanceState(Bundle state) {
        super.onSaveInstanceState(state);
        if (settings == null) {
            return;
        }
        for (Map.Entry<String, WidthField> column : widthFields.entrySet()) {
            widthDraft.putString(column.getKey(), column.getValue().view().getText().toString());
        }
        state.putBundle(VISIBILITY_DRAFT, visibilityDraft);
        state.putBundle(WIDTH_DRAFT, widthDraft);
    }

    private void addText(LinearLayout content, CharSequence text) {
        TextView line = new TextView(this);
        line.setText(text);
        line.setPadding(0, dp(8), 0, 0);
        content.addView(line);
    }

    private void addVisibility(LinearLayout content, String label, String key, boolean visible, boolean heading) {
        CheckBox checkbox = new CheckBox(this);
        checkbox.setText(label);
        checkbox.setChecked(visibilityDraft.getBoolean(key, visible));
        checkbox.setOnCheckedChangeListener((button, checked) -> visibilityDraft.putBoolean(key, checked));
        LinearLayout.LayoutParams row = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        if (heading) {
            checkbox.setTypeface(null, Typeface.BOLD);
            row.topMargin = dp(12);
        } else {
            row.setMarginStart(dp(20));
        }
        content.addView(checkbox, row);
    }

    private void addWidth(LinearLayout content, String column, String name) {
        EditText field = new EditText(this);
        field.setId(View.generateViewId());
        field.setInputType(InputType.TYPE_CLASS_NUMBER);
        field.setSingleLine(true);
        field.setSaveEnabled(false);
        field.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        field.setHint(R.string.widget_width_auto);
        Integer width = settings.columnWidthPercent(column);
        String saved = width == null ? "" : Integer.toString(width);
        field.setText(widthDraft.getString(column, saved));
        TextView label = new TextView(this);
        label.setText(getString(R.string.widget_column_width, name));
        label.setLabelFor(field.getId());
        content.addView(label);
        content.addView(field);
        widthFields.put(column, new WidthField(field, saved));
    }

    private void addButton(LinearLayout content, int label, Runnable action) {
        Button button = new Button(this);
        button.setText(label);
        button.setOnClickListener(view -> action.run());
        content.addView(button);
    }

    private void save() {
        Map<String, Integer> widths = new LinkedHashMap<>();
        for (Map.Entry<String, WidthField> column : widthFields.entrySet()) {
            WidthField field = column.getValue();
            String value = field.view().getText().toString().trim();
            if (value.equals(field.savedWidth())) {
                continue;
            }
            if (value.isEmpty()) {
                widths.put(column.getKey(), null);
                continue;
            }
            int width = 0;
            try {
                width = Integer.parseInt(value);
            } catch (NumberFormatException ignored) {
                // Oversized input is outside the permitted range.
            }
            if (!WidgetSettings.validWidth(width)) {
                field.view().setError(getString(R.string.widget_width_invalid));
                field.view().requestFocus();
                return;
            }
            widths.put(column.getKey(), width);
        }
        if (widgetStillAvailable()) {
            settings.save(visibilityDraft, widths);
            updateAndFinish();
        }
    }

    private void confirmReset() {
        new AlertDialog.Builder(this).setTitle(R.string.reset_widget)
                .setMessage(R.string.reset_widget_confirmation)
                .setNegativeButton(android.R.string.cancel, null)
                .setPositiveButton(R.string.reset_widget, (dialog, button) -> {
                    if (widgetStillAvailable()) {
                        WidgetSettings.clear(this, widgetId);
                        updateAndFinish();
                    }
                })
                .show();
    }

    private boolean widgetStillAvailable() {
        if (widgetSize() != null) {
            return true;
        }
        Toast.makeText(this, R.string.widget_removed, Toast.LENGTH_SHORT).show();
        finish();
        return false;
    }

    private UsageWidget.Size widgetSize() {
        if (widgetId <= AppWidgetManager.INVALID_APPWIDGET_ID) {
            return null;
        }
        AppWidgetManager manager = getSystemService(AppWidgetManager.class);
        AppWidgetProviderInfo info = manager == null ? null : manager.getAppWidgetInfo(widgetId);
        if (info != null) {
            for (UsageWidget.Size size : UsageWidget.Size.values()) {
                if (size.component(this).equals(info.provider)) {
                    return size;
                }
            }
        }
        return null;
    }

    private void updateAndFinish() {
        UsageWidget.updateWidget(this, widgetId);
        RefreshJob.syncPeriodicSchedule(this);
        setResult(RESULT_OK, resultIntent());
        finish();
    }

    private Intent resultIntent() {
        return new Intent().putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, widgetId);
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }
}
