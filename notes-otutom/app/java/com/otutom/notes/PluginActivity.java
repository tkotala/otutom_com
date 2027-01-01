package com.otutom.notes;

import com.otutom.notes.core.Lang;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.ImageButton;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.function.IntConsumer;

import com.otutom.notes.core.Json;
import com.otutom.notes.plugin.PluginRuntime;
import com.otutom.notes.plugin.PluginScreen;
import com.otutom.notes.plugin.PluginStore;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.Ui;

/** Sekce doplňku: spustí ho, jeho obrazovky vykreslí nativně a vrací mu klepnutí. */
public final class PluginActivity extends BaseActivity implements Bus.Listener, PluginRuntime.Callback {
    public static final String EXTRA_PLUGIN = "plugin";
    /** Z Nastavení → Doplňky: po spuštění rovnou otevře nastavení doplňku. */
    public static final String EXTRA_SETTINGS = "settings";
    /** Z přehledu Doplňky: „kolekce/klíč“ záznamu, který se má po spuštění ukázat. */
    public static final String EXTRA_RECORD = "record";
    private static final int MAX_WIDTH_DP = 760;
    /** Víc ikon by na telefonu nenechalo místo názvu. */
    private static final int MAX_ICONS = 2;
    private static final int REQ_JWPUB = 41;

    private final Handler main = new Handler(Looper.getMainLooper());
    private final Runnable refresh = this::refreshNow;
    private final Map<Integer, Integer> scrolls = new HashMap<>();
    private PluginStore.Installed plugin;
    private PluginRuntime runtime;
    private PluginScreen screen, above, below;
    private LinearLayout content, aboveBox, belowBox;
    /** Obrazovka jako chat: nejnovější dole, drží u konce, dokud uživatel neodroluje. */
    private boolean chat, stick;
    /** Jiná hodnota odKonce = skočit na konec (odeslaná zpráva). */
    private Object endKey;
    private Ui.AppBar bar;
    private ScrollView scroll;
    private ImageButton fab;
    private Map<?, ?> shown = new HashMap<>();
    private int screenNo = -1;
    /** Směr přejetí mezi sekcemi, nový obsah z té strany krátce přijede. */
    private int slide;
    private boolean canGoBack;
    // Doplněk má vlastní nastavení a uživatel v něm právě není.
    private boolean hasSettings, openSettings;
    /** Vestavěný přehled Doplňky: smí otevírat záznamy a spravovat doplňky. */
    private boolean overview, failed;
    private String openRecord;
    // První odpověď přijde na spuštění, které se nikam neposílá.
    private int sent = 1;
    /** Obsluha čekající na výběr souboru .jwpub. */
    private int jwpubDone = -1;
    private int answered;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        String id = getIntent().getStringExtra(EXTRA_PLUGIN);
        overview = PluginRuntime.OVERVIEW.equals(id);
        plugin = overview ? PluginRuntime.overviewPlugin(this) : App.get(this).plugins.get(id);
        if (plugin == null || !plugin.enabled) {
            finish();
            return;
        }
        openRecord = getIntent().getStringExtra(EXTRA_RECORD);
        if (adoptShared()) plugin = App.get(this).plugins.get(plugin.pkg.id);
        App.get(this).prefs.setLastKey(com.otutom.notes.core.MenuLayout.keyOfPlugin(plugin.pkg.id, PluginRuntime.OVERVIEW));
        openSettings = getIntent().getBooleanExtra(EXTRA_SETTINGS, false);
        buildUi();
        offerShared();
        Map<String, Object> loading = new HashMap<>();
        loading.put("typ", "prazdno");
        loading.put("text", getString(R.string.loading));
        screen.show(Collections.singletonList(loading), 0, true);
        runtime = new PluginRuntime(this, plugin, this);
    }

    private void buildUi() {
        LinearLayout root = Ui.linear(this, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);
        bar = Ui.appBar(this, R.drawable.ic_back, this::onBackPressed, plugin.pkg.sectionTitle(), null);
        bar.titleBox.setOnClickListener(v -> fire(PluginScreen.fn(shown, "onNazev"), null));
        bar.titleBox.setClickable(false);
        root.addView(bar.root);
        LinearLayout sections = new com.otutom.notes.ui.SectionSwipe(this, new com.otutom.notes.ui.SectionSwipe.Sections() {
            @Override
            public boolean has(int direction) { return tabbed() != null && tabbed().hasTab(direction); }

            @Override
            public void go(int direction) {
                slide = direction;
                tabbed().goTab(direction);
            }
        });
        root.addView(sections, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        aboveBox = edge(sections);

        FrameLayout holder = new FrameLayout(this);
        scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setClipToPadding(false);
        FrameLayout center = new FrameLayout(this);
        content = Ui.linear(this, LinearLayout.VERTICAL);
        // Překreslení nesmí samo přesunout fokus do prvního pole.
        content.setFocusableInTouchMode(true);
        int width = getResources().getDisplayMetrics().widthPixels;
        center.addView(content, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        pad(content, width);
        // Na tabletu zůstane obsah v čitelné šířce uprostřed.
        center.addOnLayoutChangeListener((v, l, t, r, b, ol, ot, or, ob) -> {
            if (r - l != or - ol) center.post(() -> pad(content, r - l));
        });
        scroll.setOnScrollChangeListener((v, x, y, ox, oy) -> stick = atEnd());
        // Klávesnice zmenší obsah: nejnovější zůstane vidět.
        scroll.addOnLayoutChangeListener((v, l, t, r, b, ol, ot, or, ob) -> {
            if (chat && stick && b - t != ob - ot) scroll.post(this::toEnd);
        });
        scroll.addView(center);
        holder.addView(scroll, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        fab = new ImageButton(this);
        fab.setImageResource(R.drawable.ic_add);
        fab.setColorFilter(Ui.WHITE);
        fab.setScaleType(ImageView.ScaleType.FIT_CENTER);
        fab.setBackground(Ui.round(Ui.GREEN, Ui.dp(this, 28)));
        fab.setElevation(Ui.dp(this, 6));
        int p = Ui.dp(this, 16);
        fab.setPadding(p, p, p, p);
        fab.setVisibility(View.GONE);
        fab.setOnClickListener(v -> {
            Object plus = shown.get("plus");
            if (plus instanceof Map) fire(PluginScreen.fn((Map<?, ?>) plus, "onClick"), null);
        });
        FrameLayout.LayoutParams flp = new FrameLayout.LayoutParams(Ui.dp(this, 56), Ui.dp(this, 56));
        flp.gravity = Gravity.BOTTOM | Gravity.END;
        flp.setMargins(0, 0, p, p);
        holder.addView(fab, flp);
        sections.addView(holder, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        belowBox = edge(sections);
        setContentView(root);
        screen = new PluginScreen(this, content, this::fire);
        above = new PluginScreen(this, aboveBox, this::fire);
        below = new PluginScreen(this, belowBox, this::fire);
    }

    /** Část obrazovky se záložkami sekcí: pevný pruh nahoře, jinak obsah; null = bez záložek. */
    private PluginScreen tabbed() {
        return above == null || screen == null ? null : above.hasTabs() ? above : screen.hasTabs() ? screen : null;
    }

    /** Pevný pruh nad nebo pod posuvným obsahem. */
    private LinearLayout edge(LinearLayout root) {
        LinearLayout box = Ui.linear(this, LinearLayout.VERTICAL);
        box.setBackgroundColor(Ui.CARD);
        box.setVisibility(View.GONE);
        root.addView(box, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        return box;
    }

    private boolean atEnd() { return scroll.getScrollY() + scroll.getHeight() >= scroll.getChildAt(0).getHeight() - Ui.dp(this, 40); }

    private void toEnd() { scroll.scrollTo(0, scroll.getChildAt(0).getHeight()); }

    private void showEdge(PluginScreen part, LinearLayout box, Object specs, boolean fresh) {
        List<?> l = specs instanceof List ? (List<?>) specs : Collections.emptyList();
        part.show(l, answered, fresh);
        box.setVisibility(l.isEmpty() ? View.GONE : View.VISIBLE);
    }

    private void pad(View content, int width) {
        int side = Math.max(Ui.dp(this, 14), (width - Ui.dp(this, MAX_WIDTH_DP)) / 2);
        // Dole místo, aby plovoucí tlačítko nezakrylo poslední řádek.
        content.setPadding(side, Ui.dp(this, 14), side, Ui.dp(this, chat ? 4 : 88));
        for (View edge : new View[]{aboveBox, belowBox}) if (edge != null) edge.setPadding(side, Ui.dp(this, 10), side, 0);
    }

    @Override
    protected void onStart() {
        super.onStart();
        Bus.register(this);
        Bus.activityStarted();
        if (screenNo >= 0) scheduleRefresh();
    }

    @Override
    protected void onStop() {
        Bus.unregister(this);
        Bus.activityStopped();
        super.onStop();
    }

    @Override
    protected void onDestroy() {
        main.removeCallbacksAndMessages(null);
        if (runtime != null) runtime.close();
        runtime = null;
        super.onDestroy();
    }

    @Override
    protected String menuPlugin() { return plugin.pkg.id; }

    @Override
    public void onBackPressed() {
        if (canGoBack && runtime != null) {
            fire(0, null);
            return;
        }
        commitCells();
        super.onBackPressed();
    }

    /** id -1 = popis funkci nemá, nic se neposílá. */
    private int fire(int id, Object value) {
        if (runtime == null || id < 0) return sent;
        commitCells();
        sent++;
        runtime.event(id, json(value));
        return sent;
    }

    @Override
    protected void refreshSettings() {
        super.refreshSettings();
        if (failed) showPlainList();
        else scheduleRefresh();
    }

    private static String json(Object value) {
        if (value instanceof String) return Json.quote((String) value);
        if (!(value instanceof String[])) return String.valueOf(value);
        StringBuilder b = new StringBuilder("[");
        for (String s : (String[]) value) b.append(b.length() > 1 ? "," : "").append(Json.quote(s));
        return b.append(']').toString();
    }

    /** Rozepsaná buňka tabulky se uloží dřív, než se stane cokoli jiného (klepnutí na pilulku, zpět, odchod). */
    private void commitCells() {
        if (runtime == null || screen == null) return;
        for (PluginScreen s : new PluginScreen[]{above, screen, below}) s.commit((id, value) -> {
            if (runtime == null) return sent;
            sent++;
            runtime.commit(id, json(value));
            return sent;
        });
    }

    @Override
    protected void onPause() {
        commitCells();
        super.onPause();
    }

    @Override
    public void onBus(String event, Object data) {
        if (Bus.REFRESH.equals(event)) scheduleRefresh();
        else if (Bus.TOAST.equals(event) && data instanceof String) Ui.toast(this, (String) data);
    }

    /** Hromadná synchronizace hlásí každý záznam zvlášť, překreslí se jednou. */
    private void scheduleRefresh() {
        main.removeCallbacks(refresh);
        main.postDelayed(refresh, 200);
    }

    private void refreshNow() {
        if (runtime == null || screenNo < 0) return;
        if (adoptShared()) {
            recreate();
            return;
        }
        sent++;
        runtime.render();
    }

    // ------------------------------------------------------------------ odpovědi doplňku

    @Override
    public void onResult(Map<?, ?> r) {
        answered++;
        canGoBack = PluginScreen.yes(r, "zpet");
        hasSettings = PluginScreen.yes(r, "nastaveni");
        App app = App.get(this);
        if (r.containsKey("nastaveni") != app.prefs.pluginHasSettings(plugin.pkg.id))
            app.prefs.setPluginHasSettings(plugin.pkg.id, r.containsKey("nastaveni"));
        Object s = r.get("obrazovka");
        if (s instanceof Map) show((Map<?, ?>) s, r.get("cislo") instanceof Double ? ((Double) r.get("cislo")).intValue() : 0);
        String error = PluginScreen.str(r, "chyba");
        if (!error.isEmpty()) {
            LogStore.log("Doplněk", plugin.pkg.id + ": " + error);
            Dialogs.info(this, plugin.pkg.title(), error);
        }
        for (Map<?, ?> e : PluginScreen.maps(r.get("ucinky"))) effect(PluginScreen.str(e, "druh"), e.get("data"));
        if (PluginScreen.yes(r, "konec") && getIntent().hasExtra(EXTRA_RECORD)) {
            finish();
            return;
        }
        if (openRecord != null && runtime != null && !isFinishing()) {
            String[] k = openRecord.split("/", 2);
            openRecord = null;
            sent++;
            runtime.record(k[0], k[1]);
        }
        if (hasSettings && openSettings) {
            openSettings = false;
            openSettings();
        }
    }

    private void openSettings() {
        if (runtime == null) return;
        commitCells();
        sent++;
        runtime.settings();
    }

    @Override
    public void onFailed(String message) {
        runtime = null;
        LogStore.log("Doplněk", plugin.pkg.id + ": " + message);
        if (isFinishing()) return;
        if (overview) {
            failed = true;
            canGoBack = false;
            showPlainList();
            Dialogs.info(this, plugin.pkg.title(), message);
            return;
        }
        new Dialogs.Builder(this).setTitle(plugin.pkg.title()).setMessage(message)
                .setPositiveButton(R.string.close, null).setOnDismissListener(d -> finish()).show();
    }

    /** Přehled selhal: doplněk musí jít vypnout nebo odinstalovat i tak. */
    private void showPlainList() {
        aboveBox.setVisibility(View.GONE);
        content.removeAllViews();
        content.addView(PluginSettings.card(this, null));
    }

    private void show(Map<?, ?> s, int no) {
        boolean fresh = no != screenNo;
        if (fresh && screenNo >= 0) {
            scrolls.put(screenNo, scroll.getScrollY());
            // Klávesnice z hledání by na nové obrazovce zakryla obsah a první Zpět by jen zavřelo ji.
            Ui.hideKeyboard(this);
        }
        shown = s;
        String title = PluginScreen.str(s, "nazev");
        bar.setTitle(title.isEmpty() ? plugin.pkg.sectionTitle() : title, PluginScreen.str(s, "podnazev"));
        bar.titleBox.setClickable(PluginScreen.fn(s, "onNazev") >= 0);
        buildActions(PluginScreen.maps(s.get("akce")));
        Object plus = s.get("plus");
        fab.setVisibility(plus instanceof Map ? View.VISIBLE : View.GONE);
        if (plus instanceof Map) fab.setContentDescription(PluginScreen.str((Map<?, ?>) plus, "text"));
        Object body = s.get("obsah");
        boolean was = chat;
        Object key = s.get("odKonce");
        chat = key != null && !Boolean.FALSE.equals(key);
        // Při čtení starších zpráv zůstane první viditelná na místě, i když nad ní něco přibude.
        View anchor = null;
        for (int i = 0; i < content.getChildCount() && anchor == null; i++) {
            View c = content.getChildAt(i);
            // Tlačítko „Starší“ zůstává nahoře, drží se až první zpráva pod ním.
            if (c.getBottom() > scroll.getScrollY() && !(c instanceof android.widget.Button)) anchor = c;
        }
        View first = anchor;
        int offset = first == null ? 0 : first.getTop() - scroll.getScrollY();
        boolean end = chat && (!was || stick || !key.equals(endKey));
        endKey = key;
        screen.show(body instanceof List ? (List<?>) body : new ArrayList<>(), answered, fresh);
        showEdge(above, aboveBox, s.get("nahore"), fresh);
        showEdge(below, belowBox, s.get("dole"), fresh);
        if (was != chat) pad(content, scroll.getWidth());
        if (slide != 0) {
            scroll.setTranslationX(slide * Ui.dp(this, 48));
            scroll.setAlpha(0.3f);
            scroll.animate().translationX(0f).alpha(1f).setDuration(150).start();
            slide = 0;
        }
        if (end && !(fresh && scrolls.containsKey(no))) {
            stick = true;
            scroll.post(this::toEnd);
            scrolls.remove(no);
            screenNo = no;
        } else if (!fresh && was && !chat) {
            scroll.post(() -> scroll.scrollTo(0, 0));
        } else if (!fresh && chat && first != null) {
            scroll.post(() -> {
                if (first.getParent() == content) scroll.scrollTo(0, first.getTop() - offset);
            });
        } else if (fresh) {
            screenNo = no;
            Integer y = scrolls.remove(no);
            scroll.post(() -> scroll.scrollTo(0, y == null ? 0 : y));
        }
    }

    /** Akce s ikonou jsou v liště, ostatní pod ⋮. Na úvodní obrazovce přidá aplikace sdílení. */
    private void buildActions(List<Map<?, ?>> actions) {
        bar.actions.removeAllViews();
        List<Map<?, ?>> more = new ArrayList<>();
        for (Map<?, ?> x : actions) {
            if (PluginScreen.str(x, "ikona").isEmpty()) {
                more.add(x);
                continue;
            }
            ImageButton b = bar.addAction(this, PluginScreen.icon(PluginScreen.str(x, "ikona")), PluginScreen.str(x, "text"),
                    () -> fire(PluginScreen.fn(x, "onClick"), null));
            if (PluginScreen.yes(x, "vybrano")) b.setColorFilter(0xFFC5E1A5);
        }
        String share = getString(R.string.plugin_share);
        Map<String, Object> shareItem = Collections.singletonMap("text", share);
        if (!canGoBack && plugin.pkg.permissions.contains("data")) {
            if (bar.actions.getChildCount() < MAX_ICONS) bar.addAction(this, R.drawable.ic_device_add, share, this::share);
            else more.add(shareItem);
        }
        Map<String, Object> settingsItem = Collections.singletonMap("text", getString(R.string.settings));
        if (hasSettings) more.add(settingsItem);
        if (more.isEmpty()) return;
        bar.addAction(this, R.drawable.ic_more, getString(R.string.plugin_more), () -> menu(plugin.pkg.title(), more, i -> {
            if (more.get(i) == shareItem) share();
            else if (more.get(i) == settingsItem) openSettings();
            else fire(PluginScreen.fn(more.get(i), "onClick"), null);
        }));
    }

    /** Bez vlastních dat doplněk rovnou ukáže data, která s námi někdo sdílí. true = přešel na ně. */
    private boolean adoptShared() {
        if (overview) return false;
        App app = App.get(this);
        if (app.db.hasPluginData(app.db.pluginSpace(plugin.spaceId), plugin.pkg.id)) return false;
        com.otutom.notes.data.Group g = app.engine.otherPluginSpace(plugin.spaceId, plugin.pkg.id);
        if (g == null) return false;
        try {
            app.engine.joinPluginSpace(plugin.pkg.id, g.id);
            return true;
        } catch (java.io.IOException e) {
            LogStore.warn("Doplněk", "přechod na sdílená data", e);
            return false;
        }
    }

    /** Vlastní data se sama neskryjí: na sdílená se jednou zeptáme, později to jde přes ikonu sdílení. */
    private void offerShared() {
        if (overview) return;
        App app = App.get(this);
        // Pozvánka v chatu se snadno přehlédne: nepotvrzenou nabídne přímo doplněk.
        com.otutom.notes.data.Db.GroupInvite inv = app.db.getPendingPluginInvite(plugin.pkg.name);
        if (inv != null && app.db.getGroup(inv.groupId) == null) {
            com.otutom.notes.data.Contact from = app.db.getContact(inv.peerId);
            String who = from == null ? com.otutom.notes.net.NetInfo.shortId(inv.peerId) : from.name;
            new Dialogs.Builder(this).setTitle(getString(R.string.plugin_invite_title, plugin.pkg.title()))
                    .setMessage(getString(R.string.plugin_invite_msg, who))
                    .setPositiveButton(R.string.accept, (d, w) -> {
                        if (!app.engine.answerGroupInvite(inv.groupId, true) || app.db.getGroup(inv.groupId) == null) {
                            Ui.toast(this, getString(R.string.invite_answer_failed));
                            return;
                        }
                        PluginSettings.join(this, plugin, inv.groupId, this::recreate);
                    })
                    .setNeutralButton(R.string.decline, (d, w) -> app.engine.answerGroupInvite(inv.groupId, false))
                    .setNegativeButton(R.string.plugin_invite_later, null).show();
            return;
        }
        com.otutom.notes.data.Group g = app.engine.otherPluginSpace(plugin.spaceId, plugin.pkg.id);
        if (g == null) return;
        String asked = "plugin_space:" + plugin.pkg.id + ":" + g.id;
        if (app.prefs.flag(asked)) return;
        app.prefs.setFlag(asked);
        Dialogs.confirm(this, getString(R.string.plugin_use_shared, g.name), getString(R.string.plugin_use_shared_msg),
                getString(R.string.plugin_use), () -> PluginSettings.join(this, plugin, g.id, this::recreate));
    }

    private void share() {
        PluginSettings.share(this, plugin, this::recreate);
    }

    private void menu(String title, List<Map<?, ?>> items, IntConsumer pick) {
        CharSequence[] names = new CharSequence[items.size()];
        for (int i = 0; i < names.length; i++) names[i] = PluginScreen.str(items.get(i), "text");
        new Dialogs.Builder(this).setTitle(title)
                .setItems(names, (d, i) -> pick.accept(i))
                .setNegativeButton(R.string.cancel, null).show();
    }

    /**
     * notes.rss.fetch (od 0.9.26) a notes.json.fetch (od 0.9.38): jen se stejnojmenným oprávněním a jen https; stáhne nejvýš 5 MB
     * za 20 s mimo hlavní vlákno, rozebere (RssFeed, JsonFeed) a pošle doplňku JSON jako text. Doplněk sám síť nemá.
     */
    private void fetch(String kind, String url, int done) {
        if (done < 0) return;
        boolean rss = kind.equals("rss");
        String what = rss ? Lang.t("Kanál") : Lang.t("Soubor");
        if (!plugin.pkg.permissions.contains(kind) || !url.startsWith("https://")) {
            fire(done, com.otutom.notes.plugin.RssFeed.error(Lang.t("Doplněk nemá oprávnění {0} nebo adresa není https.", (rss ? "RSS" : "json"))));
            return;
        }
        new Thread(() -> {
            String out;
            java.net.HttpURLConnection c = null;
            try {
                c = (java.net.HttpURLConnection) new java.net.URL(url).openConnection();
                c.setConnectTimeout(15_000);
                c.setReadTimeout(20_000);
                c.setInstanceFollowRedirects(true);
                c.setRequestProperty("User-Agent", "NotesOtuTom/" + App.versionName(this) + (rss ? " (RSS)" : ""));
                c.setRequestProperty("Accept", !rss ? "application/json" : "application/rss+xml, application/atom+xml, application/xml, text/xml");
                int code = c.getResponseCode();
                if (!c.getURL().getProtocol().equals("https")) out = com.otutom.notes.plugin.RssFeed.error(Lang.t("{0} přesměroval mimo https.", what));
                else if (code / 100 != 2) out = com.otutom.notes.plugin.RssFeed.error(Lang.t("Server odpověděl {0}.", code));
                else {
                    java.io.ByteArrayOutputStream b = new java.io.ByteArrayOutputStream();
                    try (java.io.InputStream in = c.getInputStream()) {
                        byte[] buf = new byte[16384];
                        for (int n; (n = in.read(buf)) > 0; ) {
                            b.write(buf, 0, n);
                            if (b.size() > com.otutom.notes.plugin.RssFeed.MAX_BYTES) throw new java.io.IOException(Lang.t("{0} je větší než 5 MB.", what));
                        }
                    }
                    out = rss ? com.otutom.notes.plugin.RssFeed.parse(b.toByteArray()) : com.otutom.notes.plugin.JsonFeed.parse(b.toByteArray());
                }
            } catch (java.io.IOException | RuntimeException e) {
                out = com.otutom.notes.plugin.RssFeed.error(e.getMessage() != null && e.getMessage().contains("5 MB") ? e.getMessage() : Lang.t("{0} se nepodařilo stáhnout.", what));
                LogStore.log("Doplněk", plugin.pkg.id + ": " + kind + " " + e);
            } finally {
                if (c != null) c.disconnect();
            }
            String result = out;
            runOnUiThread(() -> { if (!isFinishing()) fire(done, result); });
        }, kind).start();
    }

    /** notes.jwpub.articles (od 0.9.61): články jedné publikace přímo z jw.org. */
    private void jwpubArticles(Map<?, ?> m, int done) {
        if (done < 0) return;
        Object issue = m.get("cislo");
        int number = issue instanceof Number ? ((Number) issue).intValue() : 0;
        String symbol = PluginScreen.str(m, "symbol");
        boolean metered = Boolean.TRUE.equals(m.get("mobilni"));
        new Thread(() -> {
            String result = com.otutom.notes.plugin.JwPubFetch.articles(getApplicationContext(), plugin.pkg, symbol, number, metered);
            runOnUiThread(() -> { if (!isFinishing()) fire(done, result); });
        }, "jwpub-clanky").start();
    }

    /** notes.jwpub.pick (od 0.9.38): výběr souboru .jwpub, doplněk dostane údaje z manifestu a seznam článků, ne text. */
    private void pickJwpub(int done) {
        if (done < 0) return;
        if (!plugin.pkg.permissions.contains("jwpub")) {
            fire(done, com.otutom.notes.plugin.RssFeed.error(Lang.t("Doplněk nemá oprávnění jwpub.")));
            return;
        }
        try {
            startActivityForResult(new Intent(Intent.ACTION_GET_CONTENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*"), REQ_JWPUB);
            jwpubDone = done;
        } catch (RuntimeException e) {
            fire(done, com.otutom.notes.plugin.RssFeed.error(getString(R.string.no_app_for_file)));
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (PluginSettings.onFile(this, requestCode, resultCode, data)) return;
        if (requestCode != REQ_JWPUB || jwpubDone < 0 || runtime == null) return;
        int done = jwpubDone;
        jwpubDone = -1;
        Uri uri = resultCode == RESULT_OK && data != null ? data.getData() : null;
        if (uri == null) {
            fire(done, "{\"ok\":false,\"zruseno\":true}");
            return;
        }
        new Thread(() -> {
            String out;
            try (java.io.InputStream in = getContentResolver().openInputStream(uri)) {
                if (in == null) throw new java.io.IOException(Lang.t("prázdný soubor"));
                out = com.otutom.notes.plugin.JwPubArticles.read(in, getCacheDir());
            } catch (java.io.IOException | RuntimeException e) {
                LogStore.log("Doplněk", plugin.pkg.id + ": jwpub " + e);
                out = com.otutom.notes.plugin.RssFeed.error(Lang.t("Soubor nelze přečíst."));
            }
            String result = out;
            runOnUiThread(() -> { if (!isFinishing()) fire(done, result); });
        }, "jwpub").start();
    }

    /** notes.tags.edit a filter (od 0.9.37): společné okno štítků nad záznamy doplňku. */
    private void openTags(Map<?, ?> m, boolean filter) {
        String collection = PluginScreen.str(m, "kolekce");
        if (!com.otutom.notes.plugin.PluginHost.canTag(plugin.pkg, collection)) {
            LogStore.log("Doplněk", plugin.pkg.id + ": štítky nepovoleny");
            return;
        }
        String scope = com.otutom.notes.data.Db.pluginTagScope(App.get(this).db.pluginSpace(plugin.spaceId), plugin.pkg.id, collection);
        List<String> list = strings(m.get(filter ? "vybrane" : "klice")), words = strings(m.get("tvary"));
        int done = PluginScreen.fn(m, "onHotovo");
        if (filter) com.otutom.notes.ui.TagPicker.pluginFilter(this, scope, list, words, h -> fire(done, list.toArray(new String[0])));
        else if (!list.isEmpty()) com.otutom.notes.ui.TagPicker.plugin(this, scope, list, words, PluginScreen.str(m, "nahled"), h -> {
            if (h) fire(done, null);
        });
    }

    private static List<String> strings(Object o) {
        List<String> out = new ArrayList<>();
        if (o instanceof List) for (Object x : (List<?>) o) if (x instanceof String) out.add((String) x);
        return out;
    }

    private void openLink(String url) {
        if (!plugin.pkg.permissions.contains("odkazy") || !url.startsWith("https://")) {
            LogStore.log("Doplněk", plugin.pkg.id + ": odkaz nepovolen");
            return;
        }
        try {
            startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(url)));
        } catch (RuntimeException e) {
            Ui.toast(this, getString(R.string.plugin_no_browser));
        }
    }

    private void effect(String kind, Object data) {
        if (isFinishing()) return;
        if ("zprava".equals(kind)) {
            Ui.toast(this, String.valueOf(data));
            return;
        }
        if ("kopie".equals(kind)) {
            Ui.copy(this, plugin.pkg.title(), String.valueOf(data));
            return;
        }
        if ("odkaz".equals(kind)) {
            openLink(String.valueOf(data));
            return;
        }
        if (!(data instanceof Map)) return;
        Map<?, ?> m = (Map<?, ?>) data;
        if (overview && "zaznam".equals(kind)) {
            startActivity(new Intent(this, PluginActivity.class).putExtra(EXTRA_PLUGIN, PluginScreen.str(m, "doplnek"))
                    .putExtra(EXTRA_RECORD, PluginScreen.str(m, "kolekce") + "/" + PluginScreen.str(m, "klic")));
            return;
        }
        if (overview && "doplnek".equals(kind)) {
            PluginSettings.menu(this, PluginScreen.str(m, "doplnek"));
            return;
        }
        if (overview && "instalace".equals(kind)) {
            PluginSettings.pickPlugin(this);
            return;
        }
        if ("rss".equals(kind) || "json".equals(kind)) {
            fetch(kind, PluginScreen.str(m, "adresa"), PluginScreen.fn(m, "onHotovo"));
            return;
        }
        if ("jwpub".equals(kind)) {
            pickJwpub(PluginScreen.fn(m, "onHotovo"));
            return;
        }
        if ("jwpub_clanky".equals(kind)) {
            jwpubArticles(m, PluginScreen.fn(m, "onHotovo"));
            return;
        }
        if ("stitky".equals(kind) || "stitky_filtr".equals(kind)) {
            openTags(m, kind.equals("stitky_filtr"));
            return;
        }
        String title = PluginScreen.str(m, "nazev");
        int yes = PluginScreen.fn(m, "onAno");
        switch (kind) {
            case "dotaz": {
                String ok = PluginScreen.str(m, "ano"), no = PluginScreen.str(m, "ne");
                Dialogs.Builder b = new Dialogs.Builder(this).setTitle(title)
                        .setDanger(PluginScreen.yes(m, "nebezpecne"))
                        .setPositiveButton(ok.isEmpty() ? getString(R.string.ok) : ok, (d, w) -> fire(yes, null))
                        .setNegativeButton(R.string.cancel, null);
                if (!PluginScreen.str(m, "text").isEmpty()) b.setMessage(PluginScreen.str(m, "text"));
                if (!no.isEmpty()) b.setNeutralButton(no, (d, w) -> fire(PluginScreen.fn(m, "onNe"), null));
                b.show();
                break;
            }
            case "nabidka": {
                List<Map<?, ?>> items = PluginScreen.maps(m.get("polozky"));
                menu(title, items, i -> fire(PluginScreen.fn(items.get(i), "onClick"), null));
                break;
            }
            case "text":
                Dialogs.prompt(this, title, PluginScreen.str(m, "napoveda"), PluginScreen.str(m, "hodnota"),
                        PluginScreen.yes(m, "vice"), false, t -> fire(yes, t));
                break;
            case "datum":
                PluginScreen.pickDate(this, PluginScreen.str(m, "hodnota"), d -> fire(yes, d));
                break;
            default:
                LogStore.log("Doplněk", plugin.pkg.id + ": neznámý účinek " + kind);
        }
    }
}
