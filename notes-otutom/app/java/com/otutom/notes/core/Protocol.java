package com.otutom.notes.core;

/** Typy rámců a limity protokolu. */
public final class Protocol {
    public static final int VERSION = 1;

    public static final int HELLO = 1;

    public static final int PING = 10;
    public static final int PONG = 11;

    public static final int CONTACT_REQUEST = 20;
    public static final int CONTACT_ACCEPT = 21;
    public static final int CONTACT_DECLINE = 22;
    public static final int PROFILE = 23;
    /** Párování s ověřovacím kódem (commit-reveal): závazek, nonce, odkrytí, zrušení. */
    public static final int PAIR_COMMIT = 24;
    public static final int PAIR_NONCE = 25;
    public static final int PAIR_REVEAL = 26;
    public static final int PAIR_CANCEL = 27;
    /** Uživatel na druhém zařízení zadal správný kód a stiskl Párovat. */
    public static final int PAIR_CONFIRM = 28;
    /** Druhé zařízení mě odebralo – spojení je potřeba znovu spárovat. */
    public static final int CONTACT_REMOVED_FRAME = 29;

    public static final int TEXT = 30;
    public static final int ATTACH = 31;
    public static final int RECEIPT = 32;

    public static final int GROUP_INVITE = 40;
    public static final int GROUP_POST = 41;
    public static final int GROUP_ACCEPT = 42;
    public static final int GROUP_MEMBERS = 43;
    public static final int GROUP_LEAVE = 44;
    /** Ohraničení dávky historických příspěvků (backfill novému členovi). */
    public static final int GROUP_HISTORY_BEGIN = 45;
    public static final int GROUP_HISTORY_END = 46;
    /** Odebrání člena ze skupiny (může provést kterýkoli člen). */
    public static final int GROUP_KICK = 47;
    /** Smazání zprávy na všech zařízeních. */
    public static final int MESSAGE_DELETE = 48;

    public static final int SYNC_REQUEST = 50;

    /** Verze aplikace protějšku (bez vlivu na starší klienty, ti rámec ignorují). */
    public static final int APP_INFO = 52;

    /** Synchronizace poznámek v sešitech (stejná členská logika jako skupiny). */
    public static final int NOTE_DATA = 54;
    public static final int NOTE_SYNC_REQUEST = 55;
    public static final int NOTE_FILE_REQUEST = 56;
    public static final int NOTE_FILE_CHUNK = 57;
    public static final int NOTE_FILE_END = 58;
    public static final int NOTE_FILE_ERROR = 59;

    public static final int FILE_REQUEST = 60;
    public static final int FILE_CHUNK = 61;
    public static final int FILE_END = 62;
    public static final int FILE_ERROR = 63;

    /** Záznam doplňku podepsaný autorem (starší verze neznámý rámec přeskočí). */
    public static final int PLUGIN_DATA = 64;
    /** Známé verze záznamů doplňku v jednom úseku klíčů. */
    public static final int PLUGIN_SYNC_REQUEST = 65;
    /** Které doplňky sdíleného prostoru tu jsou a v jaké verzi. */
    public static final int PLUGIN_VERSIONS = 66;
    /** Doplněk tu chybí nebo je starší, prosba o jeho balíček. */
    public static final int PLUGIN_WANT = 67;

    /** Společné štítky mých zařízení (od 0.9.33): porovnání stavu a samotné změny, viz TagSync. */
    public static final int TAG_STATE = 68;
    public static final int TAG_DATA = 69;
    /** Označil jsem toto zařízení za své? */
    public static final int MY_DEVICE = 70;
    /** Sady zařízení, jen mezi mými zařízeními (0.9.45). */
    public static final int DEVICE_SETS = 71;
    /** Podepsaná sestava sady a souhlasy jejích členů (0.9.55). */
    public static final int SET_ROSTER = 72;

    public static final int MAX_PLUGIN_ID = 64;
    public static final int MAX_PLUGIN_COLLECTION = 32;
    public static final int MAX_PLUGIN_KEY = 100;
    public static final int MAX_PLUGIN_JSON = 180_000;
    public static final int MAX_PLUGIN_SYNC = 2000;

    public static final int MAX_TEXT = 8000;
    public static final int MAX_NOTE_TITLE = 200;
    /** Obsah poznámky včetně značek; strop kvůli rámci a synchronizaci. */
    public static final int MAX_NOTE_CONTENT = 180_000;
    public static final int MAX_NOTE_SYNC_IDS = 1000;
    public static final int MAX_NAME = 64;
    public static final int MAX_GROUP_NAME = 80;
    public static final int MAX_FILE_NAME = 200;
    /** Výchozí strop příloh; uživatel ho může v Nastavení zvýšit až do MAX_ATTACHMENT. */
    public static final int DEFAULT_ATTACHMENT_LIMIT = 1_000_000;
    /**
     * Technický strop protokolu a přenosu (pojistka proti nesmyslným hodnotám).
     * Přenos jde po blocích přímo do souboru, takže velikost paměť nezatěžuje;
     * limit z Nastavení je jen dotaz „Odeslat i tak?“.
     */
    public static final long MAX_ATTACHMENT = 1L << 40; // 1 TiB
    /** Nejvyšší limit, který jde zadat v Nastavení. */
    public static final int MAX_ATTACHMENT_SETTING = 2_000_000_000;
    public static final int FILE_CHUNK_SIZE = 16 * 1024;
    public static final int MAX_GROUP_MEMBERS = 100;
    public static final int MAX_SYNC_IDS = 100;
    public static final int MAX_SYNC_SEND = 50;

    public static final int FLAG_LAN = 1;
    public static final int FLAG_BT = 2;

    public static final int CONTACT_PENDING = 0;
    public static final int CONTACT_ACCEPTED = 1;
    /** Odebráno druhou stranou: historie zůstává, spojení ne. */
    public static final int CONTACT_REMOVED = 2;

    public static final int MEMBER_INVITED = 0;
    public static final int MEMBER_JOINED = 1;
    public static final int MEMBER_LEFT = 2;

    public static final int STATE_INCOMING = 0;
    public static final int STATE_QUEUED = 1;
    public static final int STATE_SENT = 2;
    public static final int STATE_DELIVERED = 3;
    public static final int STATE_FAILED = 4;
    /** Doručeno potvrzenkou, která přišla přes Bluetooth (BLE). */
    public static final int STATE_DELIVERED_BT = 5;

    private Protocol() {}
}
