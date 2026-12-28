package com.otutom.notes;

import android.content.Context;
import android.content.ContextWrapper;
import android.content.res.Resources;

import com.otutom.notes.core.Lang;

/** Texty ze strings.xml v jazyce z balíčku; bez balíčku nic nemění. */
public final class LangContext extends ContextWrapper {
    private Resources translated;

    public LangContext(Context base) { super(base); }

    @Override
    public Resources getResources() {
        Resources r = super.getResources();
        if (!Lang.active()) return r;
        if (translated == null) translated = new Translated(r);
        return translated;
    }

    @SuppressWarnings("deprecation")
    private static final class Translated extends Resources {
        Translated(Resources r) { super(r.getAssets(), r.getDisplayMetrics(), r.getConfiguration()); }

        @Override public CharSequence getText(int id) { return Lang.resource(super.getText(id)); }

        @Override public CharSequence getText(int id, CharSequence def) { return Lang.resource(super.getText(id, def)); }

        @Override
        public String[] getStringArray(int id) {
            String[] a = super.getStringArray(id);
            for (int i = 0; i < a.length; i++) a[i] = Lang.resource(a[i]).toString();
            return a;
        }
    }
}
