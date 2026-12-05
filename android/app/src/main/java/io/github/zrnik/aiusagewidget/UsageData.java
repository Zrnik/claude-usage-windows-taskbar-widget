package io.github.zrnik.aiusagewidget;

import java.time.Instant;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

final class UsageData {
    private static final int MAX_HISTORY_RECORDS = 2_017;
    private static final int MAX_DAYS_IN_MONTH = 31;

    enum Service {
        CLAUDE("claude", "Claude"),
        CODEX("codex", "Codex"),
        ANTIGRAVITY("antigravity", "Antigravity");

        final String key;
        final String title;

        Service(String key, String title) {
            this.key = key;
            this.title = title;
        }

        static Service fromKey(String key) {
            for (Service service : values()) {
                if (service.key.equals(key)) {
                    return service;
                }
            }
            return null;
        }
    }

    record Limit(String label, String displayLabel, double utilization, Instant resetsAt) {}
    record Sample(Instant timestamp, Map<String, Double> limits) {}
    record Account(String id, Service service, boolean hasError, List<Limit> limits, List<Sample> history) {}
    record DayEarnings(LocalDate date, double earnedCzk) {}
    record TogglProject(String name, String clientName, double hours) {}
    record TogglDetails(Integer remainingWorkdays, Integer remainingCalendarDays, Double expectedCzk,
                        Double deltaDays, Double requiredWorkdayHours, Double requiredCalendarHours,
                        List<TogglProject> projects) {}
    record Toggl(double earnedCzk, double targetCzk, LocalDate monthStart, List<DayEarnings> dailyBreakdown,
                 Double todayHours, Double dailyTargetHours, TogglDetails details) {}
    record Snapshot(List<Account> accounts, Toggl toggl) {}

    static Snapshot parse(String json, boolean includeHistory) throws JSONException {
        JSONObject root = new JSONObject(json);
        JSONArray accounts = root.getJSONArray("accounts");
        List<Account> decoded = new ArrayList<>();
        for (int i = 0; i < accounts.length(); i++) {
            JSONObject account = accounts.getJSONObject(i);
            Service service = Service.fromKey(account.getString("service"));
            if (service == null) {
                continue;
            }

            String id = account.getString("id");
            JSONArray limits = account.getJSONArray("limits");
            List<Limit> decodedLimits = new ArrayList<>();
            for (int j = 0; j < limits.length(); j++) {
                JSONObject limit = limits.getJSONObject(j);
                double utilization = limit.getDouble("utilization");
                if (!Double.isFinite(utilization) || utilization < 0 || utilization > 100) {
                    throw new JSONException("Invalid utilization");
                }
                Instant resetsAt = null;
                if (!limit.isNull("resetsAt")) {
                    try {
                        resetsAt = Instant.parse(limit.getString("resetsAt"));
                        resetsAt.toEpochMilli();
                    } catch (DateTimeParseException | ArithmeticException invalidTime) {
                        throw new JSONException("Invalid reset time");
                    }
                }
                String label = limit.getString("label");
                String displayLabel = limit.getString("displayLabel");
                decodedLimits.add(new Limit(
                        label, displayLabel.isEmpty() ? label : displayLabel, utilization, resetsAt));
            }
            List<Sample> history = includeHistory ? parseHistory(account.optJSONArray("history"), decodedLimits)
                    : Collections.emptyList();
            decoded.add(new Account(id, service, account.getBoolean("hasError"),
                    Collections.unmodifiableList(decodedLimits), history));
        }
        return new Snapshot(Collections.unmodifiableList(decoded),
                parseToggl(root.optJSONObject("toggl"), includeHistory));
    }

    private static List<Sample> parseHistory(JSONArray history, List<Limit> knownLimits) {
        if (history == null || knownLimits.isEmpty()) {
            return Collections.emptyList();
        }
        List<Sample> samples = new ArrayList<>();
        for (int i = Math.max(0, history.length() - MAX_HISTORY_RECORDS); i < history.length(); i++) {
            JSONObject sample = history.optJSONObject(i);
            JSONObject limits = sample == null ? null : sample.optJSONObject("limits");
            if (limits == null) {
                continue;
            }
            Instant timestamp;
            try {
                timestamp = Instant.parse(sample.optString("timestamp"));
            } catch (DateTimeParseException invalidTime) {
                continue;
            }
            Map<String, Double> values = new HashMap<>();
            for (Limit limit : knownLimits) {
                double value = limits.optDouble(limit.label());
                if (Double.isFinite(value) && value >= 0) {
                    values.put(limit.label(), value);
                }
            }
            if (!values.isEmpty()) {
                samples.add(new Sample(timestamp, Collections.unmodifiableMap(values)));
            }
        }
        samples.sort(Comparator.comparing(Sample::timestamp));
        return Collections.unmodifiableList(samples);
    }

    private static Toggl parseToggl(JSONObject toggl, boolean includeHistory) {
        if (toggl == null || !(toggl.opt("earnedCzk") instanceof Number earned)
                || !(toggl.opt("targetCzk") instanceof Number target)) {
            return null;
        }
        double earnedCzk = earned.doubleValue();
        double targetCzk = target.doubleValue();
        if (!Double.isFinite(earnedCzk) || !Double.isFinite(targetCzk)) {
            return null;
        }
        LocalDate monthStart = includeHistory ? parseDate(toggl.optString("monthStart")) : null;
        if (monthStart != null && monthStart.getDayOfMonth() != 1) {
            monthStart = null;
        }
        List<DayEarnings> daily = new ArrayList<>();
        JSONArray dailyBreakdown = monthStart == null ? null : toggl.optJSONArray("dailyBreakdown");
        if (dailyBreakdown != null) {
            LocalDate monthEnd = monthStart.plusMonths(1);
            for (int i = 0; i < Math.min(dailyBreakdown.length(), MAX_DAYS_IN_MONTH); i++) {
                JSONObject entry = dailyBreakdown.optJSONObject(i);
                if (entry == null) {
                    continue;
                }
                LocalDate date = parseDate(entry.optString("date"));
                double amount = entry.optDouble("earnedCzk");
                if (date != null && !date.isBefore(monthStart) && date.isBefore(monthEnd)
                        && Double.isFinite(amount)) {
                    daily.add(new DayEarnings(date, amount));
                }
            }
            daily.sort(Comparator.comparing(DayEarnings::date));
        }
        return new Toggl(earnedCzk, targetCzk, monthStart, Collections.unmodifiableList(daily),
                parseHours(toggl, "todayHours"), parseHours(toggl, "dailyTargetHours"),
                includeHistory ? parseTogglDetails(toggl.optJSONObject("details")) : null);
    }

    private static TogglDetails parseTogglDetails(JSONObject details) {
        if (details == null) {
            return null;
        }
        List<TogglProject> projects = new ArrayList<>();
        JSONArray entries = details.optJSONArray("projects");
        if (entries != null) {
            for (int i = 0; i < entries.length(); i++) {
                JSONObject entry = entries.optJSONObject(i);
                if (entry == null || !(entry.opt("name") instanceof String name) || name.trim().isEmpty()) {
                    continue;
                }
                Double hours = parseHours(entry, "hours");
                if (hours != null) {
                    String clientName = entry.opt("clientName") instanceof String client ? client.trim() : "";
                    projects.add(new TogglProject(name.trim(), clientName, hours));
                }
            }
        }
        return new TogglDetails(parseDays(details, "remainingWorkdays"), parseDays(details, "remainingCalendarDays"),
                parseFiniteNumber(details, "expectedCzk"), parseFiniteNumber(details, "deltaDays"),
                parseHours(details, "requiredWorkdayHours"), parseHours(details, "requiredCalendarHours"),
                Collections.unmodifiableList(projects));
    }

    private static Integer parseDays(JSONObject object, String field) {
        Double value = parseFiniteNumber(object, field);
        return value != null && value >= 0 && value <= Integer.MAX_VALUE && value == Math.rint(value)
                ? value.intValue() : null;
    }

    private static Double parseHours(JSONObject object, String field) {
        Double value = parseFiniteNumber(object, field);
        return value != null && value >= 0 ? value : null;
    }

    private static Double parseFiniteNumber(JSONObject object, String field) {
        if (!(object.opt(field) instanceof Number number)) {
            return null;
        }
        double value = number.doubleValue();
        return Double.isFinite(value) ? value : null;
    }

    private static LocalDate parseDate(String date) {
        try {
            LocalDate parsed = date.length() == 10 ? LocalDate.parse(date) : OffsetDateTime.parse(date).toLocalDate();
            return parsed.getYear() > 0 && parsed.getYear() <= 9_999 ? parsed : null;
        } catch (DateTimeParseException invalidDate) {
            return null;
        }
    }

    private UsageData() {}
}
