package com.otutom.notes.core;

/** Texty a jazykový balíček: náhrada češtiny, záložní jazyk, značky ze strings.xml a tvary počtu. */
public final class LangTest {
    private static int n;

    private static void eq(Object want, Object got) {
        n++;
        if (!want.equals(got)) throw new AssertionError("čekal jsem „" + want + "“, je „" + got + "“");
    }

    public static void main(String[] a) throws Exception {
        eq("Smazat „x“?", Lang.t("Smazat „{0}“?", "x"));
        eq("5 zpráv", Lang.n(5, "zpráva", "zprávy", "zpráv"));
        eq("Využito %1$s", Lang.resource("Využito %1$s"));
        Lang.load("{\"kod\":\"de\",\"texty\":{\"Smazat „{0}“?\":\"„{0}“ löschen?\",\"zpráva|zprávy|zpráv\":\"Nachricht|Nachrichten\","
                + "\"{0} z {1}\":\"{1}: {0}\",\"Přenos {0} %\":\"{0} % fertig\",\"Zpět\":\"Zurück\",\"Chyba {0}\":\"Fehler {7}\"}}",
                "{\"kod\":\"en\",\"texty\":{\"Zavřít\":\"Close\",\"Zpět\":\"Back\"}}");
        eq("de", Lang.code());
        eq("„{1}“ löschen?", Lang.t("Smazat „{0}“?", "{1}"));
        eq("1 Nachricht", Lang.n(1, "zpráva", "zprávy", "zpráv"));
        eq("5 Nachrichten", Lang.n(5, "zpráva", "zprávy", "zpráv"));
        eq("Zurück", Lang.resource("Zpět"));
        eq("Close", Lang.t("Zavřít"));
        eq("Uložit", Lang.t("Uložit"));
        eq("4: 3", String.format(Lang.resource("%1$d z %2$d").toString(), 3, 4));
        eq("7 % fertig", String.format(Lang.resource("Přenos %1$d %%").toString(), 7));
        eq("Chyba %1$s", Lang.resource("Chyba %1$s"));
        eq("{a} b {5}", Lang.fill("{{a}} {0} {5}", "b"));
        eq(1, Lang.form("ru", 22));
        eq(2, Lang.form("ru", 12));
        eq(3, Lang.form("ar", 5));
        eq("x(tr('Zurück'), 'Zpět')", Lang.asset("a.js", "x(tr('Zpět'), 'Zpět')"));
        eq("<html lang=\"de\"><h1 data-t>Zurück</h1>", Lang.asset("a.html", "<html lang=\"cs\"><h1 data-t>Zpět</h1>"));
        eq("tr('Zpět')", Lang.asset("a.css", "tr('Zpět')"));
        Lang.load("{\"kod\":\"fr\",\"texty\":{\"Zpět\":\"l'a\\\\b\\nc\",\"Dál\":\"<&\"}}", null);
        eq("tr('l\\'a\\\\b\\nc')", Lang.asset("a.js", "tr('Zpět')"));
        eq("<b data-t>&lt;&amp;</b>", Lang.asset("a.html", "<b data-t>Dál</b>"));
        eq("fr", Lang.check("{\"kod\":\"fr\",\"texty\":{}}"));
        Lang.load(null, null);
        eq("Zpět", Lang.t("Zpět"));
        System.out.println("Texty: " + n + " kontrol OK");
    }
}
