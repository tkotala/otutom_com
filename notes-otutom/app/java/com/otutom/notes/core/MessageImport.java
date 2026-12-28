package com.otutom.notes.core;

import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.charset.CharacterCodingException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Base64;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

/** Soubor se zprávami do skupiny (notes-messages/1, od 0.9.31). Celý se ověří dřív, než se cokoli uloží. */
public final class MessageImport {
    public static final String FORMAT = "notes-messages/1";
    public static final int MAX_FILE = 40_000_000;
    public static final int MAX_MESSAGES = 5_000;
    public static final int MAX_TAGS = 20;
    /** 1. 1. 2100 – pozdější čas je chyba v souboru. */
    private static final double MAX_TIME = 4_102_444_800_000d;

    public static final class Item {
        public final String key;
        public final long time;
        public final String text;
        public final List<String> tags;
        /** null = bez přílohy. */
        public final byte[] file;
        public final String fileName;
        public final String fileMime;

        Item(String key, long time, String text, List<String> tags, byte[] file, String fileName, String fileMime) {
            this.key = key;
            this.time = time;
            this.text = text;
            this.tags = tags;
            this.file = file;
            this.fileName = fileName;
            this.fileMime = fileMime;
        }
    }

    private MessageImport() {}

    /** Stejný soubor dá ve stejné skupině stejná ID, proto se opakovaným importem nic nezdvojí. */
    public static String id(String groupId, String key, boolean attachment) {
        byte[] h = Crypto.sha256((FORMAT + "\n" + groupId + "\n" + key + (attachment ? "\nfile" : ""))
                .getBytes(StandardCharsets.UTF_8));
        return Crypto.hex(Arrays.copyOf(h, 16));
    }

    public static List<Item> read(byte[] file) throws IOException {
        if (file.length > MAX_FILE) throw new IOException(Lang.t("Soubor se zprávami je příliš velký"));
        Object root;
        try {
            root = Json.parse(StandardCharsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(file)).toString());
        } catch (CharacterCodingException e) {
            throw new IOException(Lang.t("Soubor neobsahuje zprávy"), e);
        } catch (IOException e) {
            throw new IOException(Lang.t("Soubor neobsahuje zprávy"), e);
        }
        if (!(root instanceof Map) || !FORMAT.equals(((Map<?, ?>) root).get("format"))) {
            throw new IOException(Lang.t("Soubor neobsahuje zprávy"));
        }
        Object list = ((Map<?, ?>) root).get("messages");
        if (!(list instanceof List) || ((List<?>) list).isEmpty()) throw new IOException(Lang.t("V souboru nejsou žádné zprávy"));
        if (((List<?>) list).size() > MAX_MESSAGES) throw new IOException(Lang.t("Soubor má příliš mnoho zpráv"));
        List<Item> out = new ArrayList<>();
        Set<String> seen = new HashSet<>();
        for (Object o : (List<?>) list) {
            int no = out.size() + 1;
            if (!(o instanceof Map)) throw bad(no, Lang.t("není objekt"));
            Map<?, ?> m = (Map<?, ?>) o;
            Object k = m.get("key"), t = m.get("time"), x = m.get("text"), g = m.get("tags"), a = m.get("attachment");
            if (!(k instanceof String) || !((String) k).matches("[A-Za-z0-9_.:-]{1,100}")) throw bad(no, Lang.t("neplatný klíč"));
            if (!seen.add((String) k)) throw bad(no, Lang.t("opakovaný klíč"));
            if (!(t instanceof Double) || (Double) t < 1 || (Double) t > MAX_TIME) throw bad(no, Lang.t("neplatný čas"));
            if (!(x instanceof String)) throw bad(no, Lang.t("chybí text"));
            if (((String) x).length() > Protocol.MAX_TEXT) throw bad(no, Lang.t("příliš dlouhý text"));
            List<String> tags = new ArrayList<>();
            if (g != null) {
                if (!(g instanceof List) || ((List<?>) g).size() > MAX_TAGS) throw bad(no, Lang.t("neplatné štítky"));
                for (Object s : (List<?>) g) {
                    if (!(s instanceof String)) throw bad(no, Lang.t("neplatné štítky"));
                    tags.add((String) s);
                }
            }
            byte[] data = null;
            String name = null, mime = null;
            if (a != null) {
                Object n = a instanceof Map ? ((Map<?, ?>) a).get("name") : null;
                Object i = a instanceof Map ? ((Map<?, ?>) a).get("mime") : null;
                Object d = a instanceof Map ? ((Map<?, ?>) a).get("data") : null;
                if (!(n instanceof String) || ((String) n).isEmpty() || ((String) n).length() > Protocol.MAX_FILE_NAME
                        || !(i instanceof String) || !((String) i).matches("[a-z0-9.+-]{1,60}/[a-z0-9.+-]{1,60}")
                        || !(d instanceof String)) throw bad(no, Lang.t("neplatná příloha"));
                try {
                    data = Base64.getDecoder().decode((String) d);
                } catch (IllegalArgumentException e) {
                    throw bad(no, Lang.t("neplatná příloha"));
                }
                if (data.length == 0) throw bad(no, Lang.t("neplatná příloha"));
                name = (String) n;
                mime = (String) i;
            }
            if (((String) x).trim().isEmpty() && data == null) throw bad(no, Lang.t("prázdná zpráva"));
            out.add(new Item((String) k, ((Double) t).longValue(), (String) x, tags, data, name, mime));
        }
        return out;
    }

    private static IOException bad(int no, String why) {
        return new IOException(Lang.t("Zpráva {0}: {1}", no, why));
    }
}
