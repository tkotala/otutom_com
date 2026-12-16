package com.otutom.notes.service;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

import com.otutom.notes.App;

/** Po restartu telefonu obnoví běh na pozadí, pokud byl zapnutý. */
public final class BootReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        try {
            App app = App.get(context);
            if (app == null) return;
            if (!app.prefs.onboarded() || !app.prefs.serviceEnabled()) return;
            NetService.start(context);
        } catch (Throwable ignored) {
        }
    }
}
