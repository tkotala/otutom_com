package com.otutom.notes.service;

import android.app.job.JobInfo;
import android.app.job.JobParameters;
import android.app.job.JobScheduler;
import android.app.job.JobService;
import android.content.ComponentName;
import android.content.Context;
import android.os.Handler;
import android.os.Looper;

import com.otutom.notes.App;
import com.otutom.notes.LogStore;
import com.otutom.notes.plugin.JwServer;
import com.otutom.notes.plugin.JwServerWork;

/**
 * Server publikací na pozadí (od 0.9.60): práci pouští systém, jen když platí zvolené podmínky (Wi-Fi, nabíječka), po kouscích
 * do několika minut. Po každém kousku se naplánuje další, po dokončení denní kontrola v nastavenou hodinu.
 */
public final class JwServerJob extends JobService {
    private static final int ID = 7301;
    private volatile Thread worker;

    /** Nastavení se změnilo: začít hned s novými podmínkami, nebo přestat. */
    public static void changed(Context c) {
        JobScheduler s = c.getSystemService(JobScheduler.class);
        s.cancel(ID);
        JwServerWork.Target t = JwServerWork.target(App.get(c));
        if (t != null) schedule(c, t.config, 0);
    }

    /** Po spuštění aplikace a zapnutí doplňku: server má mít vždy naplánovaný další krok. */
    public static void ensure(Context c) {
        try {
            if (JwServerWork.target(App.get(c)) != null && c.getSystemService(JobScheduler.class).getPendingJob(ID) == null) changed(c);
        } catch (RuntimeException e) {
            LogStore.warn("Publikace", "plánování", e);
        }
    }

    private static void schedule(Context c, JwServer.Config k, long delay) {
        int r = c.getSystemService(JobScheduler.class).schedule(new JobInfo.Builder(ID, new ComponentName(c, JwServerJob.class))
                .setRequiredNetworkType(k.wifi ? JobInfo.NETWORK_TYPE_UNMETERED : JobInfo.NETWORK_TYPE_ANY)
                .setRequiresCharging(k.charging).setMinimumLatency(Math.max(1000, delay)).setPersisted(true).build());
        if (r != JobScheduler.RESULT_SUCCESS) LogStore.log("Publikace", "systém práci nenaplánoval");
    }

    @Override
    public boolean onStartJob(JobParameters p) {
        Thread t = new Thread(() -> {
            long delay;
            try {
                delay = JwServerWork.run(App.get(this), () -> Thread.currentThread() != worker);
            } catch (Throwable e) {
                LogStore.warn("Publikace", "zpracování", e);
                delay = 30 * 60_000L;
            }
            long next = delay;
            Thread me = Thread.currentThread();
            new Handler(Looper.getMainLooper()).post(() -> {
                if (worker != me) return; // zastavil systém nebo změna nastavení, plán už je
                worker = null;
                jobFinished(p, false);
                JwServerWork.Target k = next < 0 ? null : JwServerWork.target(App.get(this));
                if (k != null) schedule(this, k.config, next);
            });
        }, "publikace");
        t.setPriority(Thread.MIN_PRIORITY);
        worker = t;
        t.start();
        return true;
    }

    /** Podmínky přestaly platit: rozdělaný soubor se zahodí a práce se sama vrátí, až zase budou platit. */
    @Override
    public boolean onStopJob(JobParameters p) {
        worker = null;
        return JwServerWork.target(App.get(this)) != null;
    }
}
