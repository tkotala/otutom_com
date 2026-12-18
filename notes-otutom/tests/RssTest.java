package com.otutom.notes.plugin;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.util.Map;
import java.util.TreeMap;

import com.otutom.notes.core.Json;

/** RssFeed nad windows/vectors/rss/*.xml; --gen zapíše rss.json, jinak s ním porovná (C# RssFeedTests čte týž soubor). */
public final class RssTest {
    public static void main(String[] args) throws Exception {
        Path dir = Paths.get(args[0]);
        Map<String, String> got = new TreeMap<>();
        try (java.util.stream.Stream<Path> l = Files.list(dir)) {
            for (Path p : (Iterable<Path>) l.filter(x -> x.toString().endsWith(".xml"))::iterator) {
                got.put(p.getFileName().toString(), RssFeed.parse(Files.readAllBytes(p)));
            }
        }
        Path want = dir.resolve("rss.json");
        StringBuilder b = new StringBuilder("{\n");
        for (Map.Entry<String, String> e : got.entrySet()) b.append(b.length() > 2 ? ",\n" : "").append(' ').append(Json.quote(e.getKey())).append(": ").append(e.getValue());
        String json = b.append("\n}\n").toString();
        if (args.length > 1 && args[1].equals("--gen")) {
            Files.write(want, json.getBytes(StandardCharsets.UTF_8));
            System.out.println("rss.json zapsán");
            return;
        }
        if (!Json.parse(new String(Files.readAllBytes(want), StandardCharsets.UTF_8)).equals(Json.parse(json)))
            throw new AssertionError("RSS se liší od rss.json:\n" + json);
        System.out.println("RSS: " + got.size() + " kanálů OK");
    }
}
