package com.otutom.notes;

import android.app.Activity;
import android.content.Context;
import android.content.res.Configuration;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;

import com.otutom.notes.ui.SideMenu;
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
            super.attachBaseContext(new LangContext(newBase));
            return;
        }
        Configuration cfg = new Configuration(newBase.getResources().getConfiguration());
        cfg.fontScale = percent / 100f;
        super.attachBaseContext(new LangContext(newBase.createConfigurationContext(cfg)));
    }

    private static final String STATE_PLUGIN = "plugin_data_for";
    /** Doplněk, pro který se právě vybírá soubor s daty (PluginSettings). */
    String pluginDataFor;

    /** Změnil se seznam doplňků nebo jejich stav. */
    protected void refreshSettings() {
        if (sideMenu != null) sideMenu.updatePlugins();
    }

    @Override
    protected void onSaveInstanceState(Bundle out) {
        super.onSaveInstanceState(out);
        out.putString(STATE_PLUGIN, pluginDataFor);
    }

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        applyChosenTheme();
        super.onCreate(savedInstanceState);
        if (savedInstanceState != null) pluginDataFor = savedInstanceState.getString(STATE_PLUGIN);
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
        if (sideMenu != null) sideMenu.applyRail();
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

    private SideMenu sideMenu;

    /** Hlavní obrazovka má menu vlastní (umí ho ukotvit vedle obsahu). */
    protected boolean ownMenu() { return false; }

    /** Otevřený doplněk, v menu se zvýrazní. */
    protected String menuPlugin() { return null; }

    /** Odchod do sekce vybrané v menu; obrazovka s neuloženým obsahem se nejdřív zeptá. */
    protected void leave(Runnable go) { go.run(); }

    @Override
    public void setContentView(View v) {
        if (ownMenu() || !App.get(this).prefs.onboarded()) {
            super.setContentView(v);
            return;
        }
        FrameLayout box = new FrameLayout(this);
        sideMenu = SideMenu.wrap(this, box, v, menuPlugin(), this::leave);
        super.setContentView(box);
    }

    @Override
    public boolean dispatchTouchEvent(MotionEvent ev) {
        return sideMenu == null ? super.dispatchTouchEvent(ev) : sideMenu.touch(ev, super::dispatchTouchEvent);
    }

    @Override
    public boolean dispatchKeyEvent(KeyEvent e) {
        return sideMenu != null && sideMenu.key(e) || super.dispatchKeyEvent(e);
    }

    @Override
    public void onContentChanged() {
        super.onContentChanged();
        Ui.fitBars(getWindow());
    }

    /** Volá se každou sekundu, dokud je obrazovka viditelná. */
    protected void onTick() {
    }

    /** Řádek karty: název, pod ním hodnota a šipka. */
    LinearLayout valueRow(String title, String value, Runnable click) {
        LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(0, Ui.dp(this, 10), 0, Ui.dp(this, 10));
        row.setBackground(Ui.selectableRow(this));
        LinearLayout col = Ui.linear(this, LinearLayout.VERTICAL);
        col.addView(Ui.text(this, title, 16, Ui.TEXT, false));
        if (value != null && !value.isEmpty()) {
            col.addView(Ui.text(this, value, 13, Ui.TEXT2, false));
        }
        row.addView(col, new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        ImageView chevron = new ImageView(this);
        chevron.setImageResource(R.drawable.ic_chevron);
        chevron.setColorFilter(Ui.TEXT2);
        row.addView(chevron, new LinearLayout.LayoutParams(Ui.dp(this, 20), Ui.dp(this, 20)));
        row.setOnClickListener(v -> {
            if (click != null) click.run();
        });
        return row;
    }
}
