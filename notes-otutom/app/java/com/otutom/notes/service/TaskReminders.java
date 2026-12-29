package com.otutom.notes.service;

import android.app.AlarmManager;
import android.app.Notification;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;

import java.time.Instant;
import java.time.LocalDateTime;
import java.time.ZoneId;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

import com.otutom.notes.App;
import com.otutom.notes.LogStore;
import com.otutom.notes.MainActivity;
import com.otutom.notes.R;
import com.otutom.notes.data.Db;
import com.otutom.notes.plugin.PluginReminder;
import com.otutom.notes.plugin.PluginStore;
import com.otutom.notes.tasks.QuietHours;
import com.otutom.notes.tasks.Task;
import com.otutom.notes.tasks.TaskStore;

/**
 * Upozornění úkolů a denní upozornění doplňků (od 0.9.29): v systému je vždy jen nejbližší budík, ostatní se dopočítají z databáze.
 * Opakované upozornění (TaskTime ~5m) zní, dokud úkol není splněn. V Nočním klidu (QuietHours) se nic neukáže
 * a čas poslední kontroly se neposune: po konci klidu se ukáže, co mezitím přišlo, i zadržená oznámení zpráv (Notifier).
 */
public final class TaskReminders extends BroadcastReceiver {
    private static final String FIRE = "com.otutom.notes.TASK_FIRE", DONE = "com.otutom.notes.TASK_DONE",
            SNOOZE = "com.otutom.notes.TASK_SNOOZE", AGAIN = "com.otutom.notes.TASK_AGAIN";
    private static final long SNOOZE_MS = 5 * 60_000L;
    private static final Handler MAIN = new Handler(Looper.getMainLooper());
    private static Runnable pending;

    /** Úkoly se změnily synchronizací: zmeškané upozornění se ještě ukáže. Změny po sobě se sloučí. */
    public static synchronized void changed(Context c) {
        Context app = c.getApplicationContext();
        if (pending != null) MAIN.removeCallbacks(pending);
        pending = () -> new Thread(() -> run(app), "upozorneni").start();
        MAIN.postDelayed(pending, 1000);
    }

    /** Upozornění, na které právě přišel čas, úprava nesmí přeskočit. */
    public static void beforeEdit(Context c) { run(c.getApplicationContext()); }

    /** Úpravu udělal uživatel tady: na právě zadaný minulý čas se neupozorňuje. */
    public static void edited(Context c) {
        App.get(c).prefs.setTaskReminded(System.currentTimeMillis());
        changed(c);
    }

    private static synchronized void run(Context c) {
        try {
            App app = App.get(c);
            long now = System.currentTimeMillis(), last = app.prefs.taskReminded(), next = Long.MAX_VALUE;
            if (last == 0 || last > now) last = now;
            QuietHours quiet = QuietHours.parse(app.prefs.quietHours());
            LocalDateTime nowT = time(now), free = quiet.release(nowT);
            if (free.isAfter(nowT)) {
                // Noční klid: nic neukázat, poslední kontrolu nechat; probudit se na jeho konci.
                next = millis(free);
            } else {
                LocalDateTime lastT = time(last);
                TaskStore store = new TaskStore(c);
                for (TaskStore.Project p : store.projects()) {
                    for (Task t : store.tasks(p.space)) {
                        if (t.done() || t.remind == null) continue;
                        LocalDateTime due = t.remind.alarmAfter(lastT);
                        if (due != null && !due.isAfter(nowT)) show(c, p, t);
                        LocalDateTime after = t.remind.alarmAfter(nowT);
                        if (after != null) next = Math.min(next, millis(quiet.release(after)));
                    }
                }
                next = Math.min(next, plugins(c, app, lastT, nowT));
                app.prefs.setTaskReminded(now);
                Notifier.flushHeld(c);
            }
            AlarmManager am = (AlarmManager) c.getSystemService(Context.ALARM_SERVICE);
            PendingIntent pi = PendingIntent.getBroadcast(c, 0, new Intent(c, TaskReminders.class).setAction(FIRE), flags());
            am.cancel(pi);
            if (next != Long.MAX_VALUE) alarm(am, next, pi);
        } catch (Throwable t) {
            LogStore.warn("Úkoly", "upozornění", t);
        }
    }

    /** Denní upozornění doplňků (PluginReminder): ukáže, co nastalo od lastT, a vrátí nejbližší další čas. */
    private static long plugins(Context c, App app, LocalDateTime lastT, LocalDateTime nowT) {
        long next = Long.MAX_VALUE;
        for (PluginStore.Installed p : app.plugins.list()) {
            if (!p.enabled || !p.pkg.permissions.contains("upozorneni")) continue;
            PluginReminder r = PluginReminder.parse(app.plugins.getLocal(p.pkg.id, PluginReminder.LOCAL_KEY));
            if (r == null) continue;
            try {
                LocalDateTime due = r.dueBetween(lastT, nowT);
                if (due != null) {
                    List<String> rows = new ArrayList<>();
                    for (Db.PluginRow x : app.db.getPluginCollection(app.db.pluginSpace(p.spaceId), p.pkg.id, r.collection)) rows.add(x.record.json);
                    if (!PluginReminder.doneOn(rows, due.toLocalDate())) showPlugin(c, p, r);
                }
            } catch (Throwable t) {
                LogStore.warn("Doplňky", "upozornění " + p.pkg.id, t);
            }
            next = Math.min(next, millis(QuietHours.parse(app.prefs.quietHours()).release(r.nextAfter(nowT))));
        }
        return next;
    }

    private static void showPlugin(Context c, PluginStore.Installed p, PluginReminder r) {
        PendingIntent open = PendingIntent.getActivity(c, 0, new Intent(c, MainActivity.class).setAction(MainActivity.ACTION_PLUGIN)
                .setData(Uri.fromParts("doplnek", p.pkg.id, null)), flags());
        Notification.Builder b = new Notification.Builder(c, Notifier.CH_TASKS)
                .setSmallIcon(R.drawable.ic_alarm)
                .setContentTitle(r.title.isEmpty() ? p.pkg.title() : r.title)
                .setContentIntent(open)
                .setAutoCancel(true)
                .setCategory(Notification.CATEGORY_REMINDER)
                .setColor(0xFF7CB342);
        if (!r.text.isEmpty()) b.setContentText(r.text);
        Notifier.init(c);
        manager(c).notify("doplnek/" + p.pkg.id, 0, b.build());
    }

    private static LocalDateTime time(long ms) { return LocalDateTime.ofInstant(Instant.ofEpochMilli(ms), ZoneId.systemDefault()).withNano(0); }

    private static long millis(LocalDateTime t) { return t.atZone(ZoneId.systemDefault()).toInstant().toEpochMilli(); }

    /** Smí se budit přesně na minutu. Od Androidu 14 to uživatel musí povolit v systému. */
    public static boolean exact(Context c) {
        return Build.VERSION.SDK_INT < 31 || ((AlarmManager) c.getSystemService(Context.ALARM_SERVICE)).canScheduleExactAlarms();
    }

    private static void alarm(AlarmManager am, long at, PendingIntent pi) {
        if (Build.VERSION.SDK_INT < 31 || am.canScheduleExactAlarms()) am.setExactAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, at, pi);
        else am.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, at, pi);
    }

    private static int flags() { return PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE; }

    private static PendingIntent action(Context c, String action, String space, String id) {
        return PendingIntent.getBroadcast(c, 0, new Intent(c, TaskReminders.class).setAction(action)
                .setData(Uri.fromParts("ukol", space + "/" + id, null)), flags());
    }

    private static void show(Context c, TaskStore.Project p, Task t) {
        PendingIntent open = PendingIntent.getActivity(c, 0, new Intent(c, MainActivity.class).setAction(MainActivity.ACTION_TASK)
                .setData(Uri.fromParts("ukol", p.space + "/" + t.id, null)), flags());
        Notification n = new Notification.Builder(c, Notifier.CH_TASKS)
                .setSmallIcon(R.drawable.ic_alarm)
                .setContentTitle(t.title.isEmpty() ? p.name : t.title)
                .setContentText(p.name + " · " + com.otutom.notes.ui.TaskTimeDialog.format(t.remind))
                .setContentIntent(open)
                .setAutoCancel(true)
                .setCategory(Notification.CATEGORY_REMINDER)
                .setColor(0xFF7CB342)
                .addAction(new Notification.Action.Builder(null, c.getString(R.string.task_done), action(c, DONE, p.space, t.id)).build())
                .addAction(new Notification.Action.Builder(null, c.getString(R.string.task_snooze), action(c, SNOOZE, p.space, t.id)).build())
                .build();
        Notifier.init(c);
        manager(c).notify(p.space + "/" + t.id, 0, n);
    }

    private static NotificationManager manager(Context c) {
        return (NotificationManager) c.getSystemService(Context.NOTIFICATION_SERVICE);
    }

    @Override
    public void onReceive(Context c, Intent in) {
        PendingResult result = goAsync();
        new Thread(() -> {
            try {
                handle(c.getApplicationContext(), in);
            } catch (Throwable t) {
                LogStore.warn("Úkoly", "akce upozornění", t);
            } finally {
                result.finish();
            }
        }, "upozorneni").start();
    }

    private static void handle(Context c, Intent in) {
        if (in.getData() == null) {
            run(c);
            return;
        }
        String key = in.getData().getSchemeSpecificPart();
        int i = key.indexOf('/');
        TaskStore store = new TaskStore(c);
        String space = key.substring(0, i);
        Task t = store.task(space, key.substring(i + 1));
        TaskStore.Project p = store.project(space);
        if (AGAIN.equals(in.getAction())) {
            if (t == null || p == null || t.done() || t.remind == null) return;
            LocalDateTime nowT = time(System.currentTimeMillis()), free = QuietHours.parse(App.get(c).prefs.quietHours()).release(nowT);
            if (free.isAfter(nowT)) alarm((AlarmManager) c.getSystemService(Context.ALARM_SERVICE), millis(free), action(c, AGAIN, space, t.id));
            else show(c, p, t);
            return;
        }
        manager(c).cancel(key, 0);
        if (t == null) return;
        if (SNOOZE.equals(in.getAction())) {
            alarm((AlarmManager) c.getSystemService(Context.ALARM_SERVICE), System.currentTimeMillis() + SNOOZE_MS, action(c, AGAIN, space, t.id));
        } else if (DONE.equals(in.getAction()) && !t.done()) {
            store.save(space, Collections.singletonList(t.withState(Task.DONE, java.time.LocalDateTime.now())));
        }
    }
}
