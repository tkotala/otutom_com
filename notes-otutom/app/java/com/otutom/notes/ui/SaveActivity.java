package com.otutom.notes.ui;

import android.os.Bundle;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import com.otutom.notes.App;
import com.otutom.notes.BaseActivity;
import com.otutom.notes.R;
import com.otutom.notes.core.DeviceSets;

/** Obrazovka, kde změny platí až po Uložit: dole je vždy vidět, jestli je uloženo, a neuložený odchod se zeptá. */
abstract class SaveActivity extends BaseActivity {
    App app;
    Ui.AppBar bar;
    /** Obsah obrazovky pod lištou. */
    LinearLayout box;
    private LinearLayout saveBar;
    private TextView state, discard;
    private Button save;
    private boolean saving;
    private String revision = "";

    /** Načte uložený stav; false = už není co ukázat. */
    abstract boolean load();
    abstract void render();
    abstract boolean dirty();
    /** Zeptá se na potřebné, uloží a zavolá saved(). */
    abstract void save();

    @Override
    protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        app = App.get(this);
        LinearLayout root = Ui.linear(this, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);
        bar = Ui.appBar(this, R.drawable.ic_back, () -> leave(this::finish), "", null);
        root.addView(bar.root);
        box = Ui.linear(this, LinearLayout.VERTICAL);
        box.setPadding(Ui.dp(this, 14), Ui.dp(this, 8), Ui.dp(this, 14), Ui.dp(this, 24));
        ScrollView scroll = new ScrollView(this);
        scroll.addView(box);
        root.addView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        saveBar = Ui.linear(this, LinearLayout.HORIZONTAL);
        saveBar.setGravity(Gravity.CENTER_VERTICAL);
        saveBar.setBackgroundColor(Ui.CARD);
        saveBar.setElevation(Ui.dp(this, 6));
        saveBar.setPadding(Ui.dp(this, 16), Ui.dp(this, 8), Ui.dp(this, 14), Ui.dp(this, 8));
        state = Ui.text(this, "", 16, Ui.TEXT2, true);
        saveBar.addView(state, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        discard = Ui.text(this, getString(R.string.note_discard), 16, Ui.TEXT2, false);
        discard.setPadding(Ui.dp(this, 12), Ui.dp(this, 12), Ui.dp(this, 16), Ui.dp(this, 12));
        discard.setBackground(Ui.selectable(this));
        discard.setOnClickListener(v -> reload());
        saveBar.addView(discard);
        save = Ui.button(this, getString(R.string.save), true);
        save.setOnClickListener(v -> { if (dirty() && !saving) save(); });
        saveBar.addView(save, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        root.addView(saveBar);
        setContentView(root);
        reload();
    }

    final void readOnly() { saveBar.setVisibility(ViewGroup.GONE); }

    final void reload() {
        if (!load()) {
            finish();
            return;
        }
        revision = revision();
        show();
    }

    /** Překreslí obsah a řekne, jestli je uloženo. */
    final void show() {
        render();
        showState();
    }

    final void showState() {
        boolean dirty = dirty();
        state.setText(dirty ? R.string.note_unsaved_title : R.string.save_done);
        state.setTextColor(dirty ? Ui.WARN : Ui.GREEN_DARK);
        discard.setVisibility(dirty ? ViewGroup.VISIBLE : ViewGroup.GONE);
        save.setEnabled(dirty && !saving);
        save.setAlpha(dirty && !saving ? 1f : 0.45f);
    }

    /** Od potvrzení po zápis se neukládá podruhé. */
    final void saving() {
        saving = true;
        showState();
    }

    private Runnable after;

    /** Smí se volat z pozadí. */
    final void saved() {
        runOnUiThread(() -> {
            saving = false;
            if (isFinishing() || isDestroyed()) return;
            Runnable go = after;
            after = null;
            if (go != null) {
                Ui.toast(this, getString(R.string.save_done));
                go.run();
            } else reload();
        });
    }

    private String revision() { return app.db.uiRevision() + "/" + DeviceSets.sum(app.db.deviceSetRows()); }

    @Override
    protected void onTick() {
        if (saving || dirty() || revision().equals(revision)) return;
        reload();
    }

    @Override
    public void onBackPressed() { leave(this::finish); }

    @Override
    protected void leave(Runnable go) {
        if (saving) return;
        if (!dirty()) {
            go.run();
            return;
        }
        new Dialogs.Builder(this).setTitle(R.string.note_unsaved_title).setMessage(R.string.save_leave_q)
                .setPositiveButton(R.string.save, (d, w) -> {
                    after = go;
                    save();
                })
                .setNeutralButton(R.string.note_discard, (d, w) -> go.run())
                .setNegativeButton(R.string.back, null)
                .show();
    }

    /** Uživatel uložení v dotazu zrušil: zůstane tady. */
    final void saveCanceled() { after = null; }

    LinearLayout card(LinearLayout to, String head) {
        if (head != null) to.addView(ShareItems.head(this, head, false));
        LinearLayout card = Ui.linear(this, LinearLayout.VERTICAL);
        card.setBackground(Ui.rounded(this, Ui.CARD, 0, 14, 0));
        card.setPadding(Ui.dp(this, 8), Ui.dp(this, 4), Ui.dp(this, 8), Ui.dp(this, 4));
        to.addView(card);
        return card;
    }

    void button(LinearLayout to, String label, Runnable r) {
        Button b = Ui.button(this, label, false);
        b.setOnClickListener(v -> r.run());
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.topMargin = Ui.dp(this, 10);
        to.addView(b, lp);
    }
}
