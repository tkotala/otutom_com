package com.otutom.notes.service;

import android.content.Context;

import com.otutom.notes.App;

import java.util.List;
import java.util.function.Consumer;

/** Náhrada pro Obchod Play: Shizuku se nenabízí ani nedoporučuje, knihovna v balíku není. */
public final class ShizukuHold {
    public static final boolean OFFERED = false;

    public enum State { MISSING, STOPPED, DENIED, READY }

    private ShizukuHold() {}

    public static State state(Context c) { return State.MISSING; }

    /** Jako by už bylo zapnuté: upozornění na ukončování pak Shizuku nenavrhne. */
    public static boolean on(App app) { return true; }

    public static void setOn(App app, boolean on) {}

    public static void openApp(Context c) {}

    public static void request(Consumer<Boolean> done) { done.accept(false); }

    public static void started(App app) {}

    public static void apply(App app, Consumer<List<String>> done) {}
}
