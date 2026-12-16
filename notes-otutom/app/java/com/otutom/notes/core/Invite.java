package com.otutom.notes.core;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/**
 * Pozvánka ve formátu notesotutom://i/&lt;base64url&gt;.
 *
 * <p>První skenování přenese veřejný klíč majitele pozvánky. Odpověď na
 * pozvánku (druhá polovina oboustranné výměny) nese navíc 16bajtový token
 * původní pozvánky. Token je připojen až za adresy, takže starší verze
 * aplikace jej při čtení ignorují a odpověď berou jako běžnou pozvánku.</p>
 */
public final class Invite {
    public static final String PREFIX = "notesotutom://i/";
    private static final int VERSION = 1;
    /** Značka přídavného pole s tokenem, na kterou odpovídáme. */
    private static final byte[] REPLY_MAGIC = new byte[]{'B', 'T'};

    public final String peerId;
    public final byte[] pub;
    public final String name;
    public final int port;
    public final List<String> addresses;
    public final byte[] token;
    public final long created;
    /** Token pozvánky protějšku, pokud jde o druhou polovinu výměny. */
    public final byte[] replyToken;

    public Invite(String peerId, byte[] pub, String name, int port, List<String> addresses,
                  byte[] token, long created) {
        this(peerId, pub, name, port, addresses, token, created, null);
    }

    public Invite(String peerId, byte[] pub, String name, int port, List<String> addresses,
                  byte[] token, long created, byte[] replyToken) {
        this.peerId = peerId;
        this.pub = pub;
        this.name = name == null ? "" : name;
        this.port = port;
        this.addresses = addresses == null ? Collections.emptyList() : addresses;
        this.token = token;
        this.created = created;
        this.replyToken = replyToken;
    }

    public static Invite create(byte[] pub, String name, int port, List<String> addresses,
                                byte[] token) throws Exception {
        return create(pub, name, port, addresses, token, null);
    }

    public static Invite create(byte[] pub, String name, int port, List<String> addresses,
                                byte[] token, byte[] replyToken) throws Exception {
        String id = Crypto.peerId(pub);
        if (replyToken != null && replyToken.length != 16) {
            throw new IllegalArgumentException("reply token");
        }
        return new Invite(id, pub, trim(name), port, clean(addresses), token,
                System.currentTimeMillis(), replyToken);
    }

    /** Druhá polovina výměny: naskenovali jsme cizí pozvánku a vracíme svůj klíč. */
    public boolean isResponse() {
        return replyToken != null && replyToken.length == 16;
    }

    public String encode() {
        try {
            ByteArrayOutputStream bos = new ByteArrayOutputStream(320);
            DataOutputStream out = new DataOutputStream(bos);
            out.writeByte(VERSION);
            out.write(pub);
            writeString(out, name);
            out.writeInt(port);
            out.writeLong(created);
            out.writeByte(token == null ? 0 : token.length);
            if (token != null) out.write(token);
            int n = Math.min(addresses.size(), 12);
            out.writeByte(n);
            for (int i = 0; i < n; i++) writeString(out, addresses.get(i));
            if (isResponse()) {
                out.write(REPLY_MAGIC);
                out.write(replyToken);
            }
            out.flush();
            return PREFIX + Crypto.b64(bos.toByteArray());
        } catch (Exception e) {
            throw new IllegalStateException(e);
        }
    }

    public static Invite parse(String text) throws Exception {
        if (text == null) throw new IllegalArgumentException();
        String s = text.trim();
        if (!s.startsWith(PREFIX)) {
            // Tolerantní varianta: někdo mohl poslat jen base64 tělo.
            int idx = s.indexOf("notesotutom://i/");
            if (idx >= 0) s = s.substring(idx);
            else throw new IllegalArgumentException("prefix");
        }
        byte[] raw = Crypto.unb64(s.substring(PREFIX.length()).trim());
        if (raw.length < 1 + Crypto.PUB_LEN + 4 + 8 + 1 + 1 || raw.length > 4096) {
            throw new IllegalArgumentException("size");
        }
        DataInputStream in = new DataInputStream(new ByteArrayInputStream(raw));
        int ver = in.readUnsignedByte();
        if (ver != VERSION) throw new IllegalArgumentException("version");
        byte[] pub = new byte[Crypto.PUB_LEN];
        in.readFully(pub);
        // Ověříme, že klíč je platný bod křivky.
        Crypto.decodePublic(pub);
        // Jméno má až 64 znaků, v UTF-8 to může být víc než 128 bajtů.
        String name = readString(in, 255);
        int port = in.readInt();
        long created = in.readLong();
        int tokenLen = in.readUnsignedByte();
        if (tokenLen != 0 && tokenLen != 16) throw new IllegalArgumentException("token");
        byte[] token = new byte[tokenLen];
        in.readFully(token);
        int n = in.readUnsignedByte();
        if (n > 12) throw new IllegalArgumentException("addresses");
        List<String> addrs = new ArrayList<>();
        for (int i = 0; i < n; i++) {
            String a = readString(in, 200);
            if (!a.isEmpty()) addrs.add(a);
        }
        byte[] replyToken = null;
        int rest = in.available();
        if (rest == REPLY_MAGIC.length + 16) {
            byte[] magic = new byte[REPLY_MAGIC.length];
            in.readFully(magic);
            if (!java.util.Arrays.equals(magic, REPLY_MAGIC)) {
                throw new IllegalArgumentException("trailer");
            }
            replyToken = new byte[16];
            in.readFully(replyToken);
        }
        // Jiná data za adresami ignorujeme kvůli budoucím rozšířením formátu.
        String id = Crypto.peerId(pub);
        return new Invite(id, pub, name, port, addrs, token, created, replyToken);
    }

    public static String trim(String s) {
        if (s == null) return "";
        s = s.trim();
        if (s.length() > 64) {
            int end = Character.isHighSurrogate(s.charAt(63)) ? 63 : 64; // nepůlit emoji
            s = s.substring(0, end);
        }
        return s;
    }

    private static List<String> clean(List<String> in) {
        List<String> out = new ArrayList<>();
        if (in == null) return out;
        for (String s : in) {
            if (s != null && !s.trim().isEmpty() && s.length() <= 120 && !out.contains(s)) {
                out.add(s.trim());
                if (out.size() >= 12) break;
            }
        }
        return out;
    }

    private static void writeString(DataOutputStream out, String s) throws Exception {
        byte[] b = Crypto.utf8(trim(s));
        out.writeByte(b.length);
        out.write(b);
    }

    private static String readString(DataInputStream in, int max) throws Exception {
        int len = in.readUnsignedByte();
        if (len > max) throw new IllegalArgumentException("string");
        byte[] b = new byte[len];
        in.readFully(b);
        return new String(b, "UTF-8");
    }
}
