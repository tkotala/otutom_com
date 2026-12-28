package com.otutom.notes;

import android.os.Handler;
import android.os.Looper;

import java.util.concurrent.CopyOnWriteArrayList;

/** Jednoduchá in-process sběrnice událostí (bez AndroidX). */
public final class Bus {
    public static final String REFRESH = "refresh";
    public static final String CONNECTION = "connection";
    public static final String MESSAGE = "message";
    public static final String REQUEST = "request";
    public static final String TOAST = "toast";
    public static final String TRANSFER = "transfer";
    public static final String OPEN_CONVERSATION = "open_conversation";
    /** Změna stavu párování (data = Engine.Pairing). */
    public static final String PAIR = "pair";

    /** Změna ve Vysílání (položky, uzly, začátek a konec). */
    public static final String CAST = "cast";

    /** Aplikace se objevila na obrazovce. */
    public static final String VISIBLE = "visible";

    public interface Listener {
        void onBus(String event, Object data);
    }

    private static final CopyOnWriteArrayList<Listener> listeners = new CopyOnWriteArrayList<>();
    private static final Handler main = new Handler(Looper.getMainLooper());
    private static volatile boolean appVisible;
    private static final java.util.concurrent.atomic.AtomicInteger foreground =
            new java.util.concurrent.atomic.AtomicInteger();
    private static volatile String openConversation;

    private Bus() {}

    public static void register(Listener l) {
        if (l != null && !listeners.contains(l)) listeners.add(l);
    }

    public static void unregister(Listener l) {
        listeners.remove(l);
    }

    public static void post(String event, Object data) {
        main.post(() -> {
            for (Listener l : listeners) {
                try {
                    l.onBus(event, data);
                } catch (Throwable t) {
                    android.util.Log.e("VatraBus", "listener", t);
                }
            }
        });
    }

    public static void toast(String text) {
        post(TOAST, text);
    }

    public static void setAppVisible(boolean visible) {
        appVisible = visible;
    }

    public static void activityStarted() {
        if (foreground.incrementAndGet() > 0 && !appVisible) {
            appVisible = true;
            post(VISIBLE, null);
        }
    }

    public static void activityStopped() {
        if (foreground.decrementAndGet() <= 0) {
            foreground.set(0);
            appVisible = false;
            openConversation = null;
        }
    }

    private static volatile boolean pairScreen;

    /** Je otevřený průvodce přidáním zařízení (příchozí párování ukáže sám)? */
    public static boolean pairScreenOpen() {
        return pairScreen && appVisible;
    }

    public static void setPairScreenOpen(boolean open) {
        pairScreen = open;
    }

    public static boolean isAppVisible() {
        return appVisible;
    }

    public static void setOpenConversation(String key) {
        openConversation = key;
    }

    public static void clearOpenConversation(String key) {
        if (key != null && key.equals(openConversation)) openConversation = null;
    }

    public static String getOpenConversation() {
        return openConversation;
    }

    public static boolean isConversationOpen(String key) {
        return key != null && key.equals(openConversation) && appVisible;
    }
}
