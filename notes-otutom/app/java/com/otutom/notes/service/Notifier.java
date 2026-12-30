package com.otutom.notes.service;

import com.otutom.notes.core.Lang;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.graphics.Color;
import android.os.Build;

import com.otutom.notes.Bus;
import com.otutom.notes.MainActivity;
import com.otutom.notes.R;

public final class Notifier {
    public static final String CH_SERVICE = "service";
    /** Vysílání má vlastní kanál, aby nezmizelo se skrytým oznámením o běhu. */
    public static final String CH_CAST = "cast";
    public static final String CH_MESSAGES = "messages";
    public static final String CH_REQUESTS = "requests";
    public static final String CH_TASKS = "tasks";
    public static final int SERVICE_ID = 1001;
    private static final int UPDATE_ID = 1003;

    private Notifier() {}

    public static void init(Context ctx) {
        if (Build.VERSION.SDK_INT < 26) return;
        NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm == null) return;
        NotificationChannel service = new NotificationChannel(CH_SERVICE,
                ctx.getString(R.string.service_channel), NotificationManager.IMPORTANCE_LOW);
        service.setShowBadge(false);
        service.setSound(null, null);
        nm.createNotificationChannel(service);

        NotificationChannel cast = new NotificationChannel(CH_CAST,
                ctx.getString(R.string.run_cast_channel), NotificationManager.IMPORTANCE_LOW);
        cast.setShowBadge(false);
        cast.setSound(null, null);
        nm.createNotificationChannel(cast);

        NotificationChannel messages = new NotificationChannel(CH_MESSAGES,
                ctx.getString(R.string.messages_channel), NotificationManager.IMPORTANCE_HIGH);
        messages.enableVibration(true);
        messages.setShowBadge(true);
        nm.createNotificationChannel(messages);

        NotificationChannel requests = new NotificationChannel(CH_REQUESTS,
                ctx.getString(R.string.requests_channel), NotificationManager.IMPORTANCE_HIGH);
        requests.enableVibration(true);
        nm.createNotificationChannel(requests);

        NotificationChannel tasks = new NotificationChannel(CH_TASKS,
                ctx.getString(R.string.nav_tasks), NotificationManager.IMPORTANCE_HIGH);
        tasks.enableVibration(true);
        nm.createNotificationChannel(tasks);
    }

    /** Nová verze: klepnutí otevře Obchod Play, nebo web, podle toho, odkud aplikace je. */
    public static void update(Context ctx, String version) {
        NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm == null) return;
        String url = com.otutom.notes.App.updateUrl(ctx);
        PendingIntent pi = PendingIntent.getActivity(ctx, 2, new Intent(Intent.ACTION_VIEW, android.net.Uri.parse(url)),
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        nm.notify(UPDATE_ID, new Notification.Builder(ctx, CH_MESSAGES).setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(Lang.t("K dispozici je verze {0}", version)).setContentText(url)
                .setContentIntent(pi).setAutoCancel(true).setColor(Color.rgb(124, 179, 66)).build());
    }

    public static Notification foreground(Context ctx, int connections) {
        String text = connections > 0
                ? ctx.getString(R.string.service_text_connections, connections)
                : ctx.getString(R.string.service_text_idle);
        Intent open = new Intent(ctx, MainActivity.class);
        PendingIntent pi = PendingIntent.getActivity(ctx, 0, open,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        Intent stop = new Intent(ctx, NetService.class).setAction(NetService.ACTION_STOP);
        PendingIntent stopPi = PendingIntent.getService(ctx, 1, stop,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder b = new Notification.Builder(ctx, CH_SERVICE)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(ctx.getString(R.string.service_running))
                .setContentText(text)
                .setContentIntent(pi)
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .setCategory(Notification.CATEGORY_SERVICE)
                .setColor(Color.rgb(124, 179, 66))
                .addAction(0, Lang.t("Zastavit"), stopPi);
        return b.build();
    }

    public static void message(Context ctx, String key, boolean group, String title, String text) {
        if (Bus.isConversationOpen(key)) return;
        Intent open = new Intent(ctx, MainActivity.class)
                .putExtra("conv_key", key)
                .putExtra("conv_group", group);
        PendingIntent pi = PendingIntent.getActivity(ctx, key.hashCode(), open,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder b = new Notification.Builder(ctx, CH_MESSAGES)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(title)
                .setContentText(text)
                .setStyle(new Notification.BigTextStyle().bigText(text))
                .setContentIntent(pi)
                .setAutoCancel(true)
                .setCategory(Notification.CATEGORY_MESSAGE)
                .setColor(Color.rgb(124, 179, 66))
                .setGroup(key);
        notify(ctx, key.hashCode(), b.build());
    }

    public static void request(Context ctx, String peerId, String name) {
        Intent open = new Intent(ctx, MainActivity.class).putExtra("requests", true);
        PendingIntent pi = PendingIntent.getActivity(ctx, 7, open,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder b = new Notification.Builder(ctx, CH_REQUESTS)
                .setSmallIcon(R.drawable.ic_person_add)
                .setContentTitle(ctx.getString(R.string.contact_requests))
                .setContentText(ctx.getString(R.string.contact_request_incoming, name))
                .setContentIntent(pi)
                .setAutoCancel(true)
                .setCategory(Notification.CATEGORY_SOCIAL)
                .setColor(Color.rgb(124, 179, 66));
        notify(ctx, ("req:" + peerId).hashCode(), b.build());
    }

    /** Sada zařízení čeká na krok tady, nebo návrh někdo odmítl; otevře sekci Zařízení. */
    public static void setStep(Context ctx, String set, String title, String text) {
        Intent open = new Intent(ctx, MainActivity.class).putExtra(MainActivity.EXTRA_TAB, 0);
        PendingIntent pi = PendingIntent.getActivity(ctx, ("set:" + set).hashCode(), open,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        notify(ctx, ("set:" + set).hashCode(), new Notification.Builder(ctx, CH_REQUESTS)
                .setSmallIcon(R.drawable.ic_person_add)
                .setContentTitle(title)
                .setContentText(text)
                .setStyle(new Notification.BigTextStyle().bigText(text))
                .setContentIntent(pi)
                .setAutoCancel(true)
                .setCategory(Notification.CATEGORY_STATUS)
                .setColor(Color.rgb(124, 179, 66)).build());
    }

    /** Druhé zařízení chce spárovat – otevře průvodce s kódem. */
    public static void pairing(Context ctx, String peerId, String name) {
        Intent open = new Intent(ctx, com.otutom.notes.AddContactActivity.class)
                .putExtra(com.otutom.notes.AddContactActivity.EXTRA_PAIR, peerId);
        PendingIntent pi = PendingIntent.getActivity(ctx, 8, open,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder b = new Notification.Builder(ctx, CH_REQUESTS)
                .setSmallIcon(R.drawable.ic_person_add)
                .setContentTitle(ctx.getString(R.string.pair_incoming_title))
                .setContentText(name == null ? "" : name)
                .setContentIntent(pi)
                .setAutoCancel(true)
                .setTimeoutAfter(10 * 60_000L)
                .setCategory(Notification.CATEGORY_SOCIAL)
                .setColor(Color.rgb(124, 179, 66));
        // Párování dělá uživatel právě teď: Noční klid ho nezdrží.
        post(ctx, ("pair:" + peerId).hashCode(), b.build());
    }

    public static void cancel(Context ctx, String key) {
        NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
        if (key != null) synchronized (HELD) { HELD.remove(key.hashCode()); }
        if (nm != null && key != null) nm.cancel(key.hashCode());
    }

    /** Oznámení zadržená v Nočním klidu (id → oznámení); po jeho konci je ukáže TaskReminders.run. */
    private static final java.util.LinkedHashMap<Integer, Notification> HELD = new java.util.LinkedHashMap<>();

    /** Konec Nočního klidu: zadržená oznámení ven. */
    public static void flushHeld(Context ctx) {
        java.util.List<java.util.Map.Entry<Integer, Notification>> out;
        synchronized (HELD) {
            out = new java.util.ArrayList<>(HELD.entrySet());
            HELD.clear();
        }
        for (java.util.Map.Entry<Integer, Notification> e : out) post(ctx, e.getKey(), e.getValue());
    }

    private static void notify(Context ctx, int id, Notification n) {
        com.otutom.notes.tasks.QuietHours q = com.otutom.notes.tasks.QuietHours.parse(com.otutom.notes.App.get(ctx).prefs.quietHours());
        if (q.quiet(java.time.LocalDateTime.now())) {
            synchronized (HELD) {
                HELD.remove(id);
                HELD.put(id, n);
            }
            com.otutom.notes.service.TaskReminders.changed(ctx);
            return;
        }
        post(ctx, id, n);
    }

    private static void post(Context ctx, int id, Notification n) {
        try {
            NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
            if (nm != null) nm.notify(id, n);
        } catch (Throwable ignored) {
        }
    }
}
