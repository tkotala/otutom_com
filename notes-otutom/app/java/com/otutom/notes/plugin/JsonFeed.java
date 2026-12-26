package com.otutom.notes.plugin;

import java.io.IOException;

import com.otutom.notes.core.Json;

/** Stažený JSON pro doplňky s oprávněním „json“ (od 0.9.38, notes.json.fetch): {ok, data} nebo {ok: false, chyba}. Totéž JsonFeed.cs. */
public final class JsonFeed {
    private JsonFeed() {}

    public static String parse(byte[] data) {
        try {
            String t = PluginPackage.utf8(data);
            if (t.startsWith("\uFEFF")) t = t.substring(1);
            Json.parse(t);
            return "{\"ok\":true,\"data\":" + t + "}";
        } catch (IOException e) {
            return RssFeed.error("Odpověď není platný JSON.");
        }
    }
}
