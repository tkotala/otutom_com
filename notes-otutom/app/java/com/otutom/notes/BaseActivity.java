package com.otutom.notes;

import android.app.Activity;
import android.content.Context;
import android.content.res.Configuration;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;

import com.otutom.notes.ui.Ui;

/**
 * Společný základ obrazovek: zapíná volitelnou velikost písma pro celou
 * aplikaci a jednou za sekundu dává obrazovkám možnost obnovit data.
 */
public abstract class BaseActivity extends Activity {
    private final Handler ticker = new Handler(Looper.getMainLooper());
    private final Runnable tick = new Runnable() {
        @Override
        public void run() {
            try {
                onTick();
            } catch (Throwable ignored) {
            }
            ticker.postDelayed(this, 1000);
        }
    };

    @Override
    protected void attachBaseContext(Context newBase) {
        int percent = Prefs.fontPercent(newBase);
        if (percent == 100) {
            super.attachBaseContext(newBase);
            return;
        }
        Configuration cfg = new Configuration(newBase.getResources().getConfiguration());
        cfg.fontScale = percent / 100f;
        super.attachBaseContext(newBase.createConfigurationContext(cfg));
    }

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        applyChosenTheme();
        super.onCreate(savedInstanceState);
        ticker.removeCallbacks(tick);
    }

    /** Paleta i systémové téma se musí zvolit před stavěním views. */
    private void applyChosenTheme() {
        boolean dark = Prefs.dark(this);
        Ui.applyTheme(dark);
        setTheme(dark ? R.style.AppTheme_Dark : R.style.AppTheme);
    }

    @Override
    protected void onResume() {
        super.onResume();
        // Aktivita mohla v zásobníku zůstat se starým tématem.
        if (Ui.isDark() != Prefs.dark(this)) {
            applyChosenTheme();
            recreate();
            return;
        }
        ticker.removeCallbacks(tick);
        ticker.postDelayed(tick, 1000);
    }

    @Override
    protected void onPause() {
        ticker.removeCallbacks(tick);
        super.onPause();
    }

    @Override
    protected void onDestroy() {
        ticker.removeCallbacks(tick);
        super.onDestroy();
    }

    /** Volá se každou sekundu, dokud je obrazovka viditelná. */
    protected void onTick() {
    }
}
