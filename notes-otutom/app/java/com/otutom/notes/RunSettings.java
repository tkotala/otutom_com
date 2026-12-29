package com.otutom.notes;

import android.app.Activity;
import android.app.NotificationManager;
import android.content.Intent;
import android.provider.Settings;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.otutom.notes.core.RunHistory;
import com.otutom.notes.service.NetService;
import com.otutom.notes.service.Notifier;
import com.otutom.notes.service.RunWatch;
import com.otutom.notes.service.ShizukuHold;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.Ui;

/** Nastavení → Běh na pozadí a baterie: stálé oznámení a držení přes Shizuku; nahoře upozornění, jen když se ukončování na tomto zařízení opakuje (0.9.35). */
final class RunSettings {
    private final MainActivity a;
    private final App app;
    private final LinearLayout notice, hold;

    RunSettings(MainActivity a, LinearLayout network) {
        this.a = a;
        app = App.get(a);
        notice = a.valueRow(a.getString(R.string.run_notice), " ", this::openNotice);
        hold = a.valueRow(a.getString(R.string.run_shizuku), " ", this::openShizuku);
        network.addView(Ui.divider(a, Ui.DIVIDER, 1));
        network.addView(notice);
        if (ShizukuHold.OFFERED) {
            network.addView(Ui.divider(a, Ui.DIVIDER, 1));
            network.addView(hold);
        }
        refresh();
    }

    /** Stav se čte ze systému, po návratu z jeho nastavení se změní. */
    void refresh() {
        value(notice, a.getString(RunWatch.hidden(a) ? R.string.run_notice_hidden : R.string.run_notice_shown));
        int s = R.string.run_shizuku_off;
        if (ShizukuHold.on(app)) s = ShizukuHold.state(a) == ShizukuHold.State.READY ? R.string.run_shizuku_on : R.string.run_shizuku_waiting;
        value(hold, a.getString(s));
    }

    private static void value(LinearLayout row, String text) {
        ((TextView) ((ViewGroup) row.getChildAt(0)).getChildAt(1)).setText(text);
    }

    private void openNotice() {
        NotificationManager nm = a.getSystemService(NotificationManager.class);
        if (!nm.areNotificationsEnabled()) {
            launch(a, new Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, a.getPackageName()));
        } else if (RunWatch.hidden(a)) {
            openChannel();
        } else if (!NetService.running) {
            // Kanál vypnutý dřív, než se na něm oznámení služby ukázalo, systém jednou zase zapne.
            Dialogs.info(a, a.getString(R.string.run_notice), a.getString(R.string.run_notice_first));
        } else {
            Dialogs.confirm(a, a.getString(R.string.run_notice), a.getString(R.string.run_notice_how, a.getString(R.string.service_channel)),
                    a.getString(R.string.run_open), this::openChannel);
        }
    }

    private void openChannel() {
        launch(a, new Intent(Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, a.getPackageName())
                .putExtra(Settings.EXTRA_CHANNEL_ID, Notifier.CH_SERVICE));
    }

    private static void launch(Activity a, Intent i) {
        try {
            a.startActivity(i);
        } catch (Throwable t) {
            Ui.toast(a, a.getString(R.string.error));
        }
    }

    private void openShizuku() {
        String title = a.getString(R.string.run_shizuku);
        switch (ShizukuHold.state(a)) {
            case MISSING:
                Dialogs.confirm(a, title, a.getString(R.string.run_shizuku_missing), a.getString(R.string.run_shizuku_get), this::openShizukuApp);
                break;
            case STOPPED:
                Dialogs.confirm(a, title, a.getString(R.string.run_shizuku_stopped), a.getString(R.string.run_shizuku_open), this::openShizukuApp);
                break;
            default:
                Dialogs.Builder b = new Dialogs.Builder(a).setTitle(title).setMessage(R.string.run_shizuku_what)
                        .setPositiveButton(R.string.run_shizuku_set, (d, w) -> hold())
                        .setNegativeButton(R.string.cancel, null);
                if (ShizukuHold.on(app)) b.setNeutralButton(R.string.run_shizuku_stop, (d, w) -> {
                    ShizukuHold.setOn(app, false);
                    refresh();
                });
                b.show();
        }
    }

    private void openShizukuApp() {
        try {
            ShizukuHold.openApp(a);
        } catch (Throwable t) {
            Ui.toast(a, a.getString(R.string.plugin_no_browser));
        }
    }

    private void hold() {
        if (ShizukuHold.state(a) != ShizukuHold.State.READY) {
            ShizukuHold.request(ok -> {
                if (ok) apply();
                else Ui.toast(a, a.getString(R.string.run_shizuku_denied));
            });
        } else {
            apply();
        }
    }

    private void apply() {
        ShizukuHold.apply(app, lines -> {
            boolean any = false;
            for (String l : lines) any |= l.startsWith("✓");
            if (any) ShizukuHold.setOn(app, true);
            if (a.isFinishing() || a.isDestroyed()) return;
            refresh();
            Dialogs.info(a, a.getString(R.string.run_shizuku), String.join("\n", lines));
        });
    }

    /** Karta nahoře v Nastavení, nebo null: příčina a jeden krok, který má smysl zkusit. */
    View warning() {
        RunHistory.Advice d = RunWatch.advice(app);
        if (d == null) return null;
        LinearLayout card = Ui.card(a);
        card.addView(Ui.text(a, a.getString(R.string.run_warn_title), 16, Ui.WARN, true));
        int cause = RunHistory.CRASH.equals(d.cause) ? R.string.run_cause_crash : RunHistory.ANR.equals(d.cause) ? R.string.run_cause_anr
                : RunHistory.MEMORY.equals(d.cause) ? R.string.run_cause_memory : R.string.run_cause_system;
        int[] step = d.step == RunHistory.Step.BATTERY ? new int[]{R.string.run_step_battery, R.string.battery_settings}
                : d.step == RunHistory.Step.SHIZUKU ? new int[]{R.string.run_step_shizuku, R.string.run_shizuku_set}
                : d.step == RunHistory.Step.SHOW ? new int[]{R.string.run_step_show, R.string.run_open}
                : new int[]{R.string.run_step_log, R.string.share_logs};
        TextView text = Ui.text(a, a.getString(R.string.run_warn_text, d.count, Math.max(1, d.gap / 60_000L), a.getString(cause), a.getString(step[0])), 14, Ui.TEXT, false);
        text.setPadding(0, Ui.dp(a, 6), 0, Ui.dp(a, 10));
        card.addView(text);
        LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
        Button go = Ui.button(a, a.getString(step[1]), true), hide = Ui.button(a, a.getString(R.string.run_hide), false);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        lp.rightMargin = Ui.dp(a, 8);
        row.addView(go, lp);
        row.addView(hide, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        card.addView(row);
        go.setOnClickListener(v -> {
            if (d.step == RunHistory.Step.BATTERY) a.openBattery();
            else if (d.step == RunHistory.Step.SHIZUKU) openShizuku();
            else if (d.step == RunHistory.Step.SHOW) openNotice();
            else LogStore.share(a);
        });
        hide.setOnClickListener(v -> {
            RunWatch.dismiss(app);
            ((ViewGroup) card.getParent()).removeView(card);
        });
        return card;
    }
}
