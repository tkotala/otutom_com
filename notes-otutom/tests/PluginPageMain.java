package com.otutom.notes.plugin;

import java.nio.file.Files;
import java.nio.file.Paths;

import com.otutom.notes.core.Json;

/** Vypíše stránku a spouštěcí skript doplňku přesně tak, jak je dostane WebView. Argumenty: runtime.js, balíček. */
public final class PluginPageMain {
    public static void main(String[] a) throws Exception {
        PluginPackage p = PluginPackage.read(Files.readAllBytes(Paths.get(a[1])));
        String script = PluginHost.startScript(PluginPackage.utf8(Files.readAllBytes(Paths.get(a[0]))),
                PluginPackage.utf8(p.file(p.entry)));
        System.out.println("{\"page\":" + Json.quote(PluginHost.PAGE) + ",\"script\":" + Json.quote(script) + "}");
    }
}
