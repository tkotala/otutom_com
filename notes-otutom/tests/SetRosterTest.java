package com.otutom.notes.core;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.security.KeyPair;
import java.security.interfaces.ECPrivateKey;
import java.security.interfaces.ECPublicKey;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collection;
import java.util.Collections;
import java.util.List;
import java.util.Map;

/** Sestava sady: společné případy s C# (set-roster.json), podepsané záznamy (set-roster-signed.txt) a podvrhy. „gen“ soubor s podpisy vytvoří. */
public final class SetRosterTest {
    private static final String NAMED = "0123456789abcdef0123456789abcdef";

    private static List<String> words(Map<?, ?> c, String name) {
        Object s = c.get(name);
        return s == null || ((String) s).isEmpty() ? Collections.<String>emptyList() : Arrays.asList(((String) s).split(" "));
    }

    private static SetRoster.Item read(List<?> z, String set) {
        String kind = (String) z.get(0), id = (String) z.get(1);
        SetRoster.Item i;
        if (kind.equals("d")) {
            i = new SetRoster.Item(SetRoster.DOC, set, ((Number) z.get(2)).longValue());
            i.hash = id;
            i.base = ((Number) z.get(3)).longValue();
            i.signer = (String) z.get(4);
            for (String m : ((String) z.get(5)).split(" ")) i.members.add(new SetRoster.Device(m.replace("+", ""), m, new byte[0], m.endsWith("+")));
        } else if (kind.equals("o")) {
            i = new SetRoster.Item(SetRoster.OUT, set, ((Number) z.get(2)).longValue());
            i.target = id;
            i.signer = (String) z.get(3);
        } else {
            i = new SetRoster.Item(kind.equals("y") ? SetRoster.YES : SetRoster.NO, set, 0);
            i.hash = id;
            i.signer = (String) z.get(2);
        }
        return i;
    }

    private static void check(boolean ok, String what) {
        if (!ok) throw new AssertionError(what);
    }

    private static void same(Map<?, ?> c, String name, Collection<String> got) {
        String g = got == null ? "" : String.join(" ", got);
        check(String.join(" ", words(c, name)).equals(g), c.get("co") + ", " + name + ": " + g);
    }

    private static boolean one(Map<?, ?> c, String name) { return c.get(name) != null && ((Number) c.get(name)).intValue() == 1; }

    private static SetRoster.Item doc(String signer, byte[] pub, String idA, byte[] pubA, String idB, byte[] pubB, String owner) {
        SetRoster.Item d = new SetRoster.Item(SetRoster.DOC, NAMED, 2);
        d.base = 1;
        d.at = 1798600000000L;
        d.name = "Rodina a přátelé";
        d.signer = signer;
        d.pub = pub;
        d.owners.add(owner);
        d.members.add(new SetRoster.Device(idA, "Telefon", pubA, false));
        d.members.add(new SetRoster.Device(idB, "Žlutý tablet 🎉", pubB, true));
        return d;
    }

    public static void main(String[] args) throws Exception {
        KeyPair a = Crypto.generateKeyPair(), b = Crypto.generateKeyPair();
        byte[] pubA = Crypto.encodePublic((ECPublicKey) a.getPublic()), pubB = Crypto.encodePublic((ECPublicKey) b.getPublic());
        String idA = Crypto.peerId(pubA), idB = Crypto.peerId(pubB);
        SetRoster.Signer byA = x -> Crypto.sign((ECPrivateKey) a.getPrivate(), x), byB = x -> Crypto.sign((ECPrivateKey) b.getPrivate(), x);
        SetRoster.Item good = SetRoster.signed(doc(idA, pubA, idA, pubA, idB, pubB, idA), byA);
        if (args[0].equals("gen")) {
            SetRoster.Item yes = new SetRoster.Item(SetRoster.YES, NAMED, 2), out = new SetRoster.Item(SetRoster.OUT, NAMED, 2), info = new SetRoster.Item(SetRoster.INFO, NAMED, 1798600000001L);
            yes.hash = good.hash;
            yes.signer = idB;
            yes.pub = pubB;
            out.target = idB;
            out.signer = info.signer = idA;
            out.pub = info.pub = pubA;
            info.name = good.name;
            info.shares.addAll(Arrays.asList("Recepty", "Úkoly – domácnost"));
            byte[] frame = SetRoster.encodeItems(Arrays.asList(good, SetRoster.signed(yes, byB), SetRoster.signed(out, byA), SetRoster.signed(info, byA)));
            Files.write(Paths.get(args[1]), (Crypto.b64(frame) + "\n").getBytes(StandardCharsets.US_ASCII));
            return;
        }
        int n = 0;
        for (Object o : (List<?>) Json.parse(new String(Files.readAllBytes(Paths.get(args[0])), StandardCharsets.UTF_8))) {
            Map<?, ?> c = (Map<?, ?>) o;
            String self = (String) c.get("ja"), set = c.get("sada") == null ? NAMED : (String) c.get("sada");
            List<SetRoster.Item> items = new ArrayList<>();
            for (Object z : (List<?>) c.get("z")) items.add(read((List<?>) z, set));
            List<SetRoster.Item> back = new ArrayList<>(items);
            Collections.reverse(back);
            // Na pořadí záznamů nesmí záležet a zahození překonaných nesmí výsledek změnit.
            for (List<SetRoster.Item> way : Arrays.asList(items, back, SetRoster.prune(items))) {
                SetRoster.State s = SetRoster.evaluate(way);
                same(c, "plati", s.members);
                same(c, "navrh", s.proposed);
                same(c, "ztraceno", SetRoster.lost(way, s, self));
                if (c.get("spojit") != null) same(c, "spojit", SetRoster.union(way, s, self, words(c, "moje")));
                check(s.declined() == one(c, "odmitnuto"), c.get("co") + ": odmítnuto");
                check(SetRoster.autoYes(way, s, self, words(c, "znam")) == one(c, "sam"), c.get("co") + ": souhlas bez dotazu");
                check(s.ended == one(c, "konec"), c.get("co") + ": konec");
            }
            n++;
        }
        List<SetRoster.Item> signed = SetRoster.decode(Crypto.unb64(new String(Files.readAllBytes(Paths.get(args[1])), StandardCharsets.US_ASCII).trim())).items;
        check(signed.size() == 4, "podepsané záznamy");
        for (SetRoster.Item i : signed) check(SetRoster.verify(i) && Arrays.equals(i.body, SetRoster.encodeBody(i)), "záznam " + i.type);
        check(signed.get(0).members.get(1).name.equals("Žlutý tablet 🎉") && signed.get(1).hash.equals(signed.get(0).hash), "obsah záznamů");
        check(SetRoster.verify(good), "vlastní podpis");
        check(!SetRoster.verify(SetRoster.signed(doc(idA, pubA, idA, pubA, idB, pubB, idA), byB)), "cizí klíč");
        check(!SetRoster.verify(SetRoster.signed(doc(idA, pubA, idA, pubA, idB, pubA, idA), byA)), "cizí ID u klíče");
        check(!SetRoster.verify(SetRoster.signed(doc(idA, pubA, idA, pubA, idB, pubB, idB), byA)), "autor není vlastník");
        System.out.println("Sestava sady: " + n + " případů OK");
    }
}
