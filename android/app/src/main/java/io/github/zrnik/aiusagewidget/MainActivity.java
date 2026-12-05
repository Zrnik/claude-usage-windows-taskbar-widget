package io.github.zrnik.aiusagewidget;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.appwidget.AppWidgetManager;
import android.content.ActivityNotFoundException;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.graphics.Insets;
import android.graphics.Typeface;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.provider.Settings;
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

import com.journeyapps.barcodescanner.ScanIntentResult;
import com.journeyapps.barcodescanner.ScanOptions;

import java.net.URISyntaxException;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.List;

import org.json.JSONException;

import io.github.zrnik.aiusagewidget.update.ApkUpdater;

public final class MainActivity extends Activity {
    private static final int REQUEST_CAMERA = 1;
    private static final int REQUEST_PAIR = 2;
    private WidgetPreferences preferences;
    private LinearLayout limitList;
    private TextView status;
    private EditText endpoint;
    private EditText token;
    private TextView connectionSummary;
    private Button pairButton;
    private Button refreshButton;
    private Button manualButton;
    private LinearLayout manualFields;
    private final SharedPreferences.OnSharedPreferenceChangeListener refreshListener = (storage, key) -> {
        if (WidgetPreferences.SNAPSHOT.equals(key)) {
            showLimits();
        }
        if (WidgetPreferences.UPDATED_AT.equals(key) || WidgetPreferences.ERROR.equals(key)) {
            showStatus();
        }
        if (WidgetPreferences.CONNECTION_REVISION.equals(key)) {
            showConnection();
            showLimits();
            showStatus();
        }
    };

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        preferences = new WidgetPreferences(this);

        ScrollView scroll = new ScrollView(this);
        applyScrollInsets(scroll);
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
        connectionSummary = new TextView(this);
        content.addView(connectionSummary);
        pairButton = new Button(this);
        pairButton.setOnClickListener(view -> startPairing());
        content.addView(pairButton);

        refreshButton = new Button(this);
        refreshButton.setText(R.string.refresh);
        refreshButton.setOnClickListener(view -> requestRefresh());
        content.addView(refreshButton);
        Button details = new Button(this);
        details.setText(R.string.details_title);
        details.setOnClickListener(view -> startActivity(new Intent(this, DetailsActivity.class)));
        content.addView(details);
        status = new TextView(this);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        content.addView(status);

        manualButton = new Button(this);
        manualButton.setText(R.string.manual_connection);
        manualButton.setOnClickListener(view -> manualFields.setVisibility(
                manualFields.getVisibility() == View.VISIBLE ? View.GONE : View.VISIBLE));
        content.addView(manualButton);
        manualFields = verticalLayout();
        manualFields.setVisibility(View.GONE);
        content.addView(manualFields);
        endpoint = addField(manualFields, R.string.daemon_url, R.string.daemon_url_hint,
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI, "");
        token = addField(manualFields, R.string.daemon_token, R.string.daemon_token_hint,
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD, "");
        Button save = new Button(this);
        save.setText(R.string.save_refresh);
        save.setOnClickListener(view -> saveConnection());
        manualFields.addView(save);

        AppWidgetManager manager = getSystemService(AppWidgetManager.class);
        if (manager.isRequestPinAppWidgetSupported()) {
            Button pin = new Button(this);
            pin.setText(R.string.pin_widget);
            pin.setOnClickListener(view -> chooseWidgetSize(manager));
            content.addView(pin);
        }
        Button configureWidget = new Button(this);
        configureWidget.setText(R.string.configure_widgets);
        configureWidget.setOnClickListener(view -> chooseWidget(manager));
        content.addView(configureWidget);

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
        showConnection();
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

    private void chooseWidget(AppWidgetManager manager) {
        List<Integer> ids = new ArrayList<>();
        List<CharSequence> labels = new ArrayList<>();
        for (UsageWidget.Size size : UsageWidget.Size.values()) {
            for (int id : manager.getAppWidgetIds(size.component(this))) {
                ids.add(id);
                labels.add(getString(R.string.widget_instance, getString(size.title), id));
            }
        }
        AlertDialog.Builder chooser = new AlertDialog.Builder(this).setTitle(R.string.configure_widgets);
        if (ids.isEmpty()) {
            chooser.setMessage(R.string.no_widgets).setPositiveButton(android.R.string.ok, null);
        } else {
            chooser.setItems(labels.toArray(new CharSequence[0]), (dialog, index) ->
                    startActivity(new Intent(this, WidgetSettingsActivity.class)
                            .setAction(AppWidgetManager.ACTION_APPWIDGET_CONFIGURE)
                            .putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, ids.get(index))))
                    .setNegativeButton(android.R.string.cancel, null);
        }
        chooser.show();
    }

    private void startPairing() {
        if (!DaemonHttps.tailscaleInstalled(this)) {
            showPairingError(R.string.pairing_tailscale_required);
        } else if (!getPackageManager().hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY)) {
            showPairingError(R.string.pairing_no_camera);
        } else if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[] { Manifest.permission.CAMERA }, REQUEST_CAMERA);
        } else {
            scanPairingQr();
        }
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grants) {
        super.onRequestPermissionsResult(requestCode, permissions, grants);
        if (requestCode == REQUEST_CAMERA) {
            if (grants.length > 0 && grants[0] == PackageManager.PERMISSION_GRANTED) {
                scanPairingQr();
            } else {
                showPairingError(R.string.pairing_camera_denied);
            }
        }
    }

    private void scanPairingQr() {
        ScanOptions options = new ScanOptions().setDesiredBarcodeFormats(ScanOptions.QR_CODE)
                .setBeepEnabled(false).setBarcodeImageEnabled(false).setOrientationLocked(false)
                .setPrompt(getString(R.string.pairing_scan_prompt));
        startActivityForResult(options.createScanIntent(this), REQUEST_PAIR);
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode != REQUEST_PAIR || resultCode != RESULT_OK || data == null) {
            return;
        }
        ScanIntentResult scan = ScanIntentResult.parseActivityResult(resultCode, data);
        if (scan.getContents() == null) {
            return;
        }
        PairingInvite invite;
        try {
            invite = PairingInvite.parse(scan.getContents());
        } catch (JSONException | URISyntaxException | DateTimeParseException invalidQr) {
            showPairingError(R.string.pairing_invalid);
            return;
        }

        Context context = getApplicationContext();
        long revision = preferences.connection().revision();
        pairButton.setEnabled(false);
        pairButton.setText(R.string.pairing_in_progress);
        manualButton.setEnabled(false);
        manualFields.setVisibility(View.GONE);
        new Thread(() -> {
            PairingClient.Result result = PairingClient.pair(context, invite);
            runOnUiThread(() -> {
                boolean paired = result.error() == 0 && revision == preferences.connection().revision();
                if (paired) {
                    preferences.savePairing(invite, result.token());
                    RefreshJob.syncPeriodicSchedule(context);
                    UsageWidget.updateAll(context);
                    requestRefresh();
                }
                if (!isFinishing() && !isDestroyed()) {
                    pairButton.setEnabled(true);
                    manualButton.setEnabled(true);
                    showConnection();
                    if (result.error() != 0) {
                        showPairingError(result.error());
                    }
                }
            });
        }, "daemon-pairing").start();
    }

    private void showPairingError(int message) {
        AlertDialog.Builder dialog = new AlertDialog.Builder(this)
                .setTitle(R.string.pairing_title).setMessage(message)
                .setNegativeButton(android.R.string.cancel, null);
        if (message == R.string.pairing_tailscale_required) {
            dialog.setPositiveButton(R.string.pairing_install_tailscale, (ignored, which) -> openSettingsLink(
                    new Intent(Intent.ACTION_VIEW, Uri.parse("https://play.google.com/store/apps/details?id="
                            + DaemonHttps.TAILSCALE_PACKAGE))));
        } else if (message == R.string.pairing_tailscale_offline || message == R.string.pairing_tailscale_denied
                || message == R.string.pairing_tailscale_unreachable) {
            dialog.setPositiveButton(R.string.pairing_open_tailscale, (ignored, which) ->
                    openSettingsLink(getPackageManager().getLaunchIntentForPackage(DaemonHttps.TAILSCALE_PACKAGE)));
        } else if (message == R.string.pairing_camera_denied) {
            dialog.setPositiveButton(R.string.open_settings, (ignored, which) -> openSettingsLink(
                    new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + getPackageName()))));
        }
        dialog.show();
    }

    private void openSettingsLink(Intent intent) {
        try {
            if (intent != null) {
                startActivity(intent);
                return;
            }
        } catch (ActivityNotFoundException unavailable) {
            // An Android build without a handler can still display the pairing instructions.
        }
        Toast.makeText(this, R.string.pairing_app_unavailable, Toast.LENGTH_LONG).show();
    }

    private void showConnection() {
        WidgetPreferences.Connection connection = preferences.connection();
        if (pairButton.isEnabled()) {
            pairButton.setText(connection.isPaired() ? R.string.pairing_again : R.string.pairing_scan);
        }
        connectionSummary.setVisibility(connection.isConfigured() ? View.VISIBLE : View.GONE);
        if (connection.isConfigured()) {
            int mode = connection.isPaired()
                    ? (connection.tailscale() ? R.string.connection_tailscale : R.string.connection_direct)
                    : R.string.connection_manual;
            connectionSummary.setText(getString(mode, connection.endpoint()));
        }
        refreshButton.setVisibility(connection.isConfigured() ? View.VISIBLE : View.GONE);
        endpoint.setText(connection.isPaired() ? "" : connection.endpoint());
        token.setText(connection.isPaired() ? "" : connection.token());
    }

    private void saveConnection() {
        String url = endpoint.getText().toString().trim();
        String bearer = token.getText().toString().trim();
        if (preferences.connection().isPaired() || !url.isEmpty() || !bearer.isEmpty()) {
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
            requestRefresh();
        }
    }

    private void requestRefresh() {
        boolean queued = RefreshJob.schedule(this, true);
        Toast.makeText(this, queued ? R.string.refresh_requested : R.string.refresh_failed, Toast.LENGTH_SHORT)
                .show();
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

    static void applyScrollInsets(ScrollView scroll) {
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
