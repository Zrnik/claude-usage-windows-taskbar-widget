package io.github.zrnik.aiusagewidget;

import android.app.job.JobInfo;
import android.app.job.JobParameters;
import android.app.job.JobScheduler;
import android.app.job.JobService;
import android.content.ComponentName;
import android.content.Context;
import android.content.SharedPreferences;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;

import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;

public final class RefreshJob extends JobService {
    private static final int IMMEDIATE_JOB_ID = 101;
    private static final int PERIODIC_JOB_ID = 102;
    private static final long REFRESH_INTERVAL_MILLIS = TimeUnit.MINUTES.toMillis(15);
    private static final ExecutorService NETWORK = Executors.newFixedThreadPool(2);
    private final Map<Integer, RunningJob> running = new HashMap<>();
    private long nextRequest;
    private long latestAppliedRequest;

    private record RunningJob(long request, Future<?> task) {}

    static boolean schedule(Context context, boolean userRequested) {
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        if (!userRequested && scheduler.getPendingJob(IMMEDIATE_JOB_ID) != null) {
            return true;
        }
        ComponentName service = new ComponentName(context, RefreshJob.class);
        JobInfo.Builder job = new JobInfo.Builder(IMMEDIATE_JOB_ID, service);
        if (userRequested && Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            if (scheduler.schedule(job.setExpedited(true).build()) == JobScheduler.RESULT_SUCCESS) {
                return true;
            }
            job = new JobInfo.Builder(IMMEDIATE_JOB_ID, service);
        }
        return scheduler.schedule(job.build()) == JobScheduler.RESULT_SUCCESS;
    }

    static void syncPeriodicSchedule(Context context) {
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        JobInfo scheduled = scheduler.getPendingJob(PERIODIC_JOB_ID);
        if (!UsageWidget.hasWidgets(context) || !new WidgetPreferences(context).connection().isConfigured()) {
            if (scheduled != null) {
                scheduler.cancel(PERIODIC_JOB_ID);
            }
        } else if (scheduled == null) {
            JobInfo periodic = new JobInfo.Builder(PERIODIC_JOB_ID, new ComponentName(context, RefreshJob.class))
                    .setPeriodic(REFRESH_INTERVAL_MILLIS)
                    .setPersisted(true)
                    .build();
            scheduler.schedule(periodic);
        }
    }

    @Override
    public boolean onStartJob(JobParameters params) {
        WidgetPreferences preferences = new WidgetPreferences(this);
        WidgetPreferences.Connection connection = preferences.connection();
        int jobId = params.getJobId();
        if (!connection.isConfigured() || (jobId == PERIODIC_JOB_ID && !UsageWidget.hasWidgets(this))) {
            return false;
        }
        long request = ++nextRequest;
        Handler main = new Handler(Looper.getMainLooper());
        Future<?> task = NETWORK.submit(() -> {
            UsageClient.Result result = UsageClient.fetch(this, connection);
            main.post(() -> {
                RunningJob job = running.get(jobId);
                if (job == null || job.request() != request) {
                    return;
                }
                running.remove(jobId);
                // A manual refresh can finish while an earlier periodic request is still in flight.
                if (request > latestAppliedRequest && connection.equals(preferences.connection())) {
                    latestAppliedRequest = request;
                    SharedPreferences.Editor editor = preferences.storage.edit();
                    if (result.error() == null) {
                        editor.putString(WidgetPreferences.SNAPSHOT, result.body())
                                .putLong(WidgetPreferences.UPDATED_AT, System.currentTimeMillis())
                                .remove(WidgetPreferences.ERROR);
                    } else {
                        editor.putString(WidgetPreferences.ERROR, result.error());
                    }
                    editor.apply();
                    UsageWidget.updateAll(this);
                }
                jobFinished(params, false);
            });
        });
        running.put(jobId, new RunningJob(request, task));
        return true;
    }

    @Override
    public boolean onStopJob(JobParameters params) {
        RunningJob job = running.remove(params.getJobId());
        if (job != null) {
            job.task().cancel(true);
        }
        return false;
    }

    @Override
    public void onDestroy() {
        for (RunningJob job : running.values()) {
            job.task().cancel(true);
        }
        running.clear();
        super.onDestroy();
    }
}
