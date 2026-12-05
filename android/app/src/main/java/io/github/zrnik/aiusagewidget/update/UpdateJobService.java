package io.github.zrnik.aiusagewidget.update;

import android.app.job.JobParameters;
import android.app.job.JobService;

import java.util.concurrent.Future;

public final class UpdateJobService extends JobService {
    private Future<?> task;
    private JobParameters current;

    @Override
    public boolean onStartJob(JobParameters params) {
        current = params;
        task = ApkUpdater.submitBackgroundCheck(getApplicationContext(), () -> {
            if (current == params) {
                current = null;
                task = null;
                jobFinished(params, false);
            }
        });
        return true;
    }

    @Override
    public boolean onStopJob(JobParameters params) {
        if (current != null && current.getJobId() == params.getJobId() && task != null) {
            task.cancel(true);
            task = null;
            current = null;
        }
        return true;
    }
}
