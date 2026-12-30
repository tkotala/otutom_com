package com.otutom.notes.ui;

import com.otutom.notes.core.MenuLayout;
import android.app.Activity;
import android.content.Intent;
import android.graphics.Rect;
import android.graphics.Typeface;
import android.os.Build;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.VelocityTracker;
import android.view.View;
import android.view.ViewConfiguration;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.function.Consumer;
import java.util.function.Predicate;

import com.otutom.notes.App;
import com.otutom.notes.IdentityStore;
import com.otutom.notes.LogStore;
import com.otutom.notes.MainActivity;
import com.otutom.notes.PluginActivity;
import com.otutom.notes.R;
import com.otutom.notes.net.NetInfo;
import com.otutom.notes.plugin.PluginRuntime;
import com.otutom.notes.plugin.PluginStore;

/** Vysouvací menu se sekcemi, společné všem obrazovkám. */
public final class SideMenu {
    /** Obrazovka, nad kterou menu leží. */
    public interface Host {
        void openTab(int tab);

        void openPlugin(String id);

        /** Zvýrazněná sekce, -1 = žádná. */
        int tab();

        /** Otevřený doplněk, nebo null. */
        String plugin();

        /** Špendlík přepnul pruh ikon; na širokém displeji se tím mění rozvržení. */
        default void railChanged() {}
    }

    /** Prvek s vlastním přejetím doprava (řádek úkolu, obrázek): v levé třetině má přednost menu, dál prvek. */
    public interface Swipeable {
    }

    private final Activity a;
    private final App app;
    private final FrameLayout root;
    private final Host host;
    public FrameLayout overlay;
    public LinearLayout panel;
    public int width;
    /** Položky nad zelenou čarou (posouvají se) a pod ní; pořadí a skrytí podle Nastavení (MenuLayout). */
    private LinearLayout topSections, bottomSections;
    private TextView name;
    private TextView status;
    private ImageView lanIcon;
    private ImageView btIcon;
    /** Semafor v zasunutém pruhu: obě ikony pod sebou, v rozbaleném menu mizí. */
    private LinearLayout railNet;
    private ImageView railLan, railBt;
    private static boolean netStateKnown;
    private static boolean lastLanOn;
    private static boolean lastBtOn;
    private boolean open;
    private View scrim;
    /** Pruh ikon vlevo: zasunuté menu ukazuje jen ikony, vysunutí odkryje názvy. */
    private boolean rail, railAllowed = true, docked;
    private final int railWidth;
    /** Obsah obrazovky, který se odsune o šířku pruhu. */
    private View content;
    /** Co je v pruhu useknuté (popisky, verze), se odkrývá postupně. */
    private final List<View> fade = new ArrayList<>();
    private ImageView pin;
    private float shown;
    private android.animation.ValueAnimator anim;
    /** Tažení menu prstem: 0 = nic, 1 = vysouvání, 2 = zasouvání. */
    private int drag;
    private boolean candidate;
    private float dragStartX;
    private float dragStartY;
    private float dragStartProgress;
    private VelocityTracker dragVelocity;
    /** Prst, který gesto začal; další prsty panel neposunou. */
    private int dragPointer;
    /** Kam nejdál se panel při tomto tažení dostal (1 = vysunutý). */
    private float dragReached;
    private final List<Item> items = new ArrayList<>();

    /** root = celá obrazovka, menu se do ní přidá navrch. */
    public SideMenu(Activity a, FrameLayout root, Host host) {
        this.a = a;
        this.root = root;
        this.host = host;
        app = App.get(a);
        railWidth = Ui.dp(a, 44);
        build();
    }

    /** Menu pro obrazovku nad hlavní: obal s obsahem a vybranou sekci otevře hlavní obrazovka. */
    public static SideMenu wrap(Activity a, FrameLayout box, View content, String plugin, Consumer<Runnable> leave) {
        box.addView(content, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        SideMenu[] m = new SideMenu[1];
        m[0] = new SideMenu(a, box, new Host() {
            private Intent main() {
                return new Intent(a, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
            }

            @Override
            public void openTab(int tab) {
                m[0].close();
                leave.accept(() -> a.startActivity(main().putExtra(MainActivity.EXTRA_TAB, tab), still(a)));
            }

            @Override
            public void openPlugin(String id) {
                if (id.equals(plugin)) return;
                leave.accept(() -> a.startActivities(new Intent[]{main(), new Intent(a, PluginActivity.class).putExtra(PluginActivity.EXTRA_PLUGIN, id)}, still(a)));
            }

            @Override
            public int tab() { return -1; }

            @Override
            public String plugin() { return plugin; }
        });
        m[0].setContent(content);
        return m[0];
    }

    /** Přepnutí sekce z menu: obrazovka nepřijíždí, jen se vymění obsah (jinak jsou chvíli vidět dva pruhy). */
    public static android.os.Bundle still(Activity a) {
        return android.app.ActivityOptions.makeCustomAnimation(a, 0, 0).toBundle();
    }

    /** Tlačítko Zpět otevřené menu jen zavře. */
    public boolean key(KeyEvent e) {
        if (!open || e.getKeyCode() != KeyEvent.KEYCODE_BACK) return false;
        if (e.getAction() == KeyEvent.ACTION_UP) close();
        return true;
    }

    public boolean isOpen() { return open; }

    /** Menu je trvale vedle obsahu (široký displej). */
    public void dock() {
        docked = true;
        open = false;
        if (anim != null) anim.cancel();
        overlay.setVisibility(View.GONE);
        panel.setClipBounds(null);
        panel.setTranslationX(0f);
        for (View v : fade) v.setAlpha(1f);
        // Ikony spojení pro pruh by se jinak kreslily přes řádek LAN / BT.
        railNet.setAlpha(0f);
        applyRail();
    }

    /** Menu je zase vysouvací (panel je zpátky ve vrstvě). */
    public void undock() {
        docked = false;
        applyRail();
    }

    /** Odkud nejdál jde menu vytáhnout: polovina šířky, nad prvkem s vlastním přejetím třetina, nad odrolovaným pruhem jen okraj. */
    private float reach(View v, float x, float y) {
        int w = root.getWidth();
        if (v.getVisibility() != View.VISIBLE) return w / 2f;
        int[] at = new int[2];
        v.getLocationOnScreen(at);
        if (x < at[0] || y < at[1] || x >= at[0] + v.getWidth() || y >= at[1] + v.getHeight()) return w / 2f;
        if (v.canScrollHorizontally(-1)) return Ui.dp(a, 40);
        // V doplňku s předchozí sekcí patří přejetí doprava jí, menu zůstává okraj nebo pruh ikon.
        if (v instanceof SectionSwipe && ((SectionSwipe) v).hasPrevious()) return Ui.dp(a, 40);
        float r = v instanceof Swipeable ? w / 3f : w / 2f;
        if (v instanceof ViewGroup) {
            ViewGroup g = (ViewGroup) v;
            for (int i = 0; i < g.getChildCount(); i++) r = Math.min(r, reach(g.getChildAt(i), x, y));
        }
        return r;
    }


    private void build() {
        overlay = new FrameLayout(a);
        overlay.setVisibility(View.GONE);
        scrim = new View(a);
        scrim.setBackgroundColor(0x99000000);
        scrim.setOnClickListener(v -> close());
        overlay.addView(scrim, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        width = Math.min(Ui.dp(a, 300),
                (int) (a.getResources().getDisplayMetrics().widthPixels * 0.84f));
        panel = new LinearLayout(a) {
            /** Useknutá část panelu v pruhu nesmí brát klepnutí, ta patří obsahu. */
            @Override
            public boolean dispatchTouchEvent(MotionEvent ev) {
                if (ev.getActionMasked() == MotionEvent.ACTION_DOWN && rail && ev.getX() > visibleWidth()) return false;
                return super.dispatchTouchEvent(ev);
            }
        };
        panel.setOrientation(LinearLayout.VERTICAL);
        panel.setBackgroundColor(Ui.NAVY);
        FrameLayout.LayoutParams plp = new FrameLayout.LayoutParams(width,
                ViewGroup.LayoutParams.MATCH_PARENT);
        plp.gravity = Gravity.START;
        overlay.addView(panel, plp);

        LinearLayout header = Ui.linear(a, LinearLayout.HORIZONTAL);
        header.setGravity(Gravity.CENTER_VERTICAL);
        header.setPadding(Ui.dp(a, 4), Ui.dp(a, 30), Ui.dp(a, 8), Ui.dp(a, 22));
        // V pruhu klepnutí na avatar menu vysune.
        header.setOnClickListener(v -> {
            if (!open) open();
        });
        IdentityStore.Identity id = IdentityStore.get(a);
        header.addView(Ui.avatar(a, app.prefs.name(), 36));
        LinearLayout hcol = Ui.linear(a, LinearLayout.VERTICAL);
        name = Ui.text(a, app.prefs.name(), 18, Ui.WHITE, true);
        name.setSingleLine(true);
        name.setEllipsize(TextUtils.TruncateAt.END);
        status = Ui.text(a, "ID " + NetInfo.shortId(id.id), 12, 0xFFB8C4CF, false);
        status.setSingleLine(true);
        hcol.addView(name);
        hcol.addView(status);
        LinearLayout.LayoutParams hlp = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        hlp.leftMargin = Ui.dp(a, 12);
        header.addView(hcol, hlp);
        fade.add(hcol);
        pin = new ImageView(a);
        pin.setImageResource(R.drawable.ic_pin);
        int pp = Ui.dp(a, 10);
        pin.setPadding(pp, pp, pp, pp);
        pin.setBackground(Ui.selectableRow(a));
        pin.setOnClickListener(v -> {
            app.prefs.setMenuRail(!app.prefs.menuRail());
            host.railChanged();
            applyRail();
            updatePin();
        });
        header.addView(pin, new LinearLayout.LayoutParams(Ui.dp(a, 44), Ui.dp(a, 44)));
        fade.add(pin);
        updatePin();
        panel.addView(header);
        panel.addView(Ui.divider(a, 0xFF33475C, 1));

        // Sekce se posouvají, když se s doplňky nebo na šířku nevejdou.
        LinearLayout sections = Ui.linear(a, LinearLayout.VERTICAL);
        ScrollView scroll = new ScrollView(a);
        scroll.addView(sections);
        panel.addView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        topSections = sections;
        // Fronta a Nastavení dole, těsně nad semaforem LAN/BT.
        // Zelený oddělovač: pod ním obecné volby (Velikost písma, Nastavení).
        View sep = Ui.divider(a, Ui.GREEN, 2);
        LinearLayout.LayoutParams seplp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, Ui.dp(a, 2));
        seplp.topMargin = Ui.dp(a, 6);
        seplp.bottomMargin = Ui.dp(a, 4);
        // Čára přes celou šířku menu (uživatel 18. 12.).
        panel.addView(sep, seplp);
        bottomSections = Ui.linear(a, LinearLayout.VERTICAL);
        panel.addView(bottomSections);
        updatePlugins();
        updateSelection();

        // Semafor spojení: dvě jednobarevné ikony. Neaktivní šedá,
        // navázané spojení zelená. LAN je primární, BLE běží trvale.
        LinearLayout net = Ui.linear(a, LinearLayout.HORIZONTAL);
        net.setGravity(Gravity.CENTER_VERTICAL);
        net.setPadding(Ui.dp(a, 11), Ui.dp(a, 12), Ui.dp(a, 20), Ui.dp(a, 4));
        lanIcon = new ImageView(a);
        lanIcon.setImageResource(R.drawable.ic_wifi);
        lanIcon.setContentDescription(a.getString(R.string.net_lan));
        net.addView(lanIcon, new LinearLayout.LayoutParams(Ui.dp(a, 22), Ui.dp(a, 22)));
        TextView lanLabel = Ui.text(a, a.getString(R.string.net_lan), 13, 0xFFB8C4CF, false);
        LinearLayout.LayoutParams llp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        llp.leftMargin = Ui.dp(a, 7);
        net.addView(lanLabel, llp);
        fade.add(lanLabel);
        btIcon = new ImageView(a);
        btIcon.setImageResource(R.drawable.ic_bluetooth);
        btIcon.setContentDescription(a.getString(R.string.net_ble));
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                Ui.dp(a, 22), Ui.dp(a, 22));
        blp.leftMargin = Ui.dp(a, 26);
        net.addView(btIcon, blp);
        fade.add(btIcon);
        TextView btLabel = Ui.text(a, a.getString(R.string.net_ble), 13, 0xFFB8C4CF, false);
        LinearLayout.LayoutParams btlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        btlp.leftMargin = Ui.dp(a, 7);
        net.addView(btLabel, btlp);
        fade.add(btLabel);
        fade.add(lanIcon);
        // V pruhu (44 dp) se celý řádek nevejde: ikony LAN a BT pod sebou,
        // po rozbalení menu se prolnou do běžného řádku.
        railNet = Ui.linear(a, LinearLayout.VERTICAL);
        railNet.setGravity(Gravity.CENTER_HORIZONTAL);
        railNet.setPadding(0, Ui.dp(a, 8), 0, 0);
        railLan = new ImageView(a);
        railLan.setImageResource(R.drawable.ic_wifi);
        railLan.setContentDescription(a.getString(R.string.net_lan));
        railNet.addView(railLan, new LinearLayout.LayoutParams(Ui.dp(a, 20), Ui.dp(a, 20)));
        railBt = new ImageView(a);
        railBt.setImageResource(R.drawable.ic_bluetooth);
        railBt.setContentDescription(a.getString(R.string.net_ble));
        LinearLayout.LayoutParams rbp = new LinearLayout.LayoutParams(Ui.dp(a, 20), Ui.dp(a, 20));
        rbp.topMargin = Ui.dp(a, 6);
        railNet.addView(railBt, rbp);
        FrameLayout netBox = new FrameLayout(a);
        netBox.addView(net, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.CENTER_VERTICAL));
        netBox.addView(railNet, new FrameLayout.LayoutParams(railWidth,
                ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.START));
        railNet.setAlpha(0f);
        panel.addView(netBox);

        TextView footer = Ui.text(a, App.versionLabel(a) + "\nApache 2.0",
                11, 0xFF8FA3B5, false);
        footer.setPadding(Ui.dp(a, 11), Ui.dp(a, 4), Ui.dp(a, 20), Ui.dp(a, 24));
        footer.setLineSpacing(Ui.dp(a, 2), 1f);
        panel.addView(footer);
        fade.add(footer);

        root.addView(overlay, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        // Systémové gesto Zpět bere tažení od levého okraje. Pás uprostřed
        // výšky (Android dovolí nejvýš 200 dp) necháme aplikaci, aby šlo
        // menu vytáhnout i přímo od kraje.
        if (Build.VERSION.SDK_INT >= 29) {
            root.addOnLayoutChangeListener((v, l, t, r, b, ol, ot, or, ob) -> {
                int h = b - t;
                int band = Math.min(Ui.dp(a, 200), h);
                int top = Math.max(0, (h - band) / 2);
                v.setSystemGestureExclusionRects(Collections.singletonList(
                        new Rect(0, top, Ui.dp(a, 32), top + band)));
            });
        }
    }

    /** Položky menu v uloženém pořadí (sekce, doplňky, Velikost písma, Nastavení); volá se i po změně doplňků. */
    public void updatePlugins() {
        topSections.removeAllViews();
        bottomSections.removeAllViews();
        items.clear();
        List<MenuLayout.Entry> l = layout(app);
        for (MenuLayout.Entry e : MenuLayout.visible(l, false)) topSections.addView(entryRow(e));
        for (MenuLayout.Entry e : MenuLayout.visible(l, true)) bottomSections.addView(entryRow(e));
        updateSelection();
    }

    /** Položky menu podle Nastavení se zapnutými doplňky, které mají sekci. */
    public static List<MenuLayout.Entry> layout(App app) {
        List<String> ids = new ArrayList<>();
        for (PluginStore.Installed p : app.plugins.list()) if (p.enabled && p.pkg.section != null) ids.add(p.pkg.id);
        return MenuLayout.resolve(app.prefs.menuOrder(), app.prefs.menuHidden(), ids);
    }

    /** Klíč MenuLayout pro sekci hlavní obrazovky (Vysílání a Fronta patří k Zařízením). */
    public static String keyOf(int tab) {
        switch (tab) {
            case MainActivity.TAB_GROUPS: return MenuLayout.GROUPS;
            case MainActivity.TAB_NOTES: return MenuLayout.NOTES;
            case MainActivity.TAB_TASKS: return MenuLayout.TASKS;
            case MainActivity.TAB_SETTINGS: return MenuLayout.SETTINGS;
            default: return MenuLayout.DEVICES;
        }
    }

    /** Sekce hlavní obrazovky pro klíč, -1 = doplněk nebo nic. */
    public static int tabOf(String key) {
        switch (key) {
            case MenuLayout.DEVICES: return MainActivity.TAB_DEVICES;
            case MenuLayout.GROUPS: return MainActivity.TAB_GROUPS;
            case MenuLayout.NOTES: return MainActivity.TAB_NOTES;
            case MenuLayout.TASKS: return MainActivity.TAB_TASKS;
            case MenuLayout.SETTINGS: return MainActivity.TAB_SETTINGS;
            default: return -1;
        }
    }

    /** Název položky menu (i pro Nastavení → Menu). */
    public static String label(Activity a, App app, String key) {
        switch (key) {
            case MenuLayout.DEVICES: return a.getString(R.string.nav_contacts);
            case MenuLayout.GROUPS: return a.getString(R.string.nav_groups);
            case MenuLayout.NOTES: return a.getString(R.string.nav_notes);
            case MenuLayout.TASKS: return a.getString(R.string.nav_tasks);
            case MenuLayout.PLUGINS: return a.getString(R.string.settings_plugins);
            case MenuLayout.FONT: return a.getString(R.string.settings_font_size);
            case MenuLayout.SETTINGS: return a.getString(R.string.nav_settings);
            case MenuLayout.LINE: return a.getString(R.string.menu_line);
            default:
                PluginStore.Installed p = app.plugins.get(key.substring(MenuLayout.PLUGIN.length()));
                return p != null && p.pkg.section != null ? p.pkg.sectionTitle() : key;
        }
    }

    /** Ikona položky menu; doplněk s vlastní ikonou (sekce.svg) ji dostane jako Drawable. */
    public static android.graphics.drawable.Drawable icon(Activity a, App app, String key) {
        int res;
        switch (key) {
            case MenuLayout.DEVICES: res = R.drawable.ic_devices; break;
            case MenuLayout.GROUPS: res = R.drawable.ic_chat; break;
            case MenuLayout.NOTES: res = R.drawable.ic_notes; break;
            case MenuLayout.TASKS: res = R.drawable.ic_list_check; break;
            case MenuLayout.PLUGINS: res = R.drawable.ic_extension; break;
            case MenuLayout.FONT: res = R.drawable.ic_font_size; break;
            case MenuLayout.SETTINGS: res = R.drawable.ic_settings; break;
            default:
                PluginStore.Installed p = app.plugins.get(key.substring(Math.min(key.length(), MenuLayout.PLUGIN.length())));
                if (p == null) { res = R.drawable.ic_grid; break; }
                SvgDrawable own = SvgDrawable.of(p.pkg.sectionSvg);
                if (own != null) return own;
                res = sectionIcon(p.pkg.sectionIcon);
        }
        return a.getDrawable(res).mutate();
    }

    private LinearLayout entryRow(MenuLayout.Entry e) {
        LinearLayout row = row(R.drawable.ic_grid, label(a, app, e.key));
        ImageView img = (ImageView) row.getChildAt(0);
        img.setImageDrawable(icon(a, app, e.key));
        img.setColorFilter(0xFFB8C4CF);
        if (MenuLayout.FONT.equals(e.key)) {
            row.setOnClickListener(v -> showFontDialog());
            return row;
        }
        String id = MenuLayout.pluginOf(e.key, PluginRuntime.OVERVIEW);
        if (id != null) {
            row.setOnClickListener(v -> {
                close();
                host.openPlugin(id);
            });
        } else {
            int tab = tabOf(e.key);
            row.setOnClickListener(v -> host.openTab(tab));
        }
        items.add(new Item(row, img, (TextView) row.getChildAt(1), e.key));
        return row;
    }

    /** Ikona sekce doplňku podle manifestu (sekce.ikona). */
    public static int sectionIcon(String name) {
        switch (name) {
            case "kniha": return R.drawable.ic_book_open;
            case "ruce": return R.drawable.ic_pray;
            case "usmev": return R.drawable.ic_smile;
            case "kalendar": return R.drawable.ic_calendar_month;
            case "film": return R.drawable.ic_movie;
            default: return R.drawable.ic_grid;
        }
    }

    private void updatePin() {
        boolean on = app.prefs.menuRail();
        pin.setColorFilter(on ? 0xFFC5E1A5 : 0xFF8FA3B5);
        pin.setRotation(on ? 0f : 45f);
        pin.setContentDescription(a.getString(on ? R.string.menu_unpin : R.string.menu_pin));
    }

    /** Obsah, který pruh ikon odsune doprava. */
    public void setContent(View v) {
        content = v;
        applyRail();
    }

    /** Fotoaparát a prohlížeč obrázků chtějí celou šířku. */
    public void allowRail(boolean on) {
        railAllowed = on;
        applyRail();
    }

    /** Pruh ikon podle nastavení; volá se i po návratu na obrazovku (nastavení se mohlo změnit jinde). */
    public void applyRail() {
        rail = railAllowed && !docked && app.prefs.menuRail();
        if (pin != null) updatePin();
        if (content != null && content.getLayoutParams() instanceof ViewGroup.MarginLayoutParams) {
            ViewGroup.MarginLayoutParams lp = (ViewGroup.MarginLayoutParams) content.getLayoutParams();
            int inset = rail ? railWidth : 0;
            if (lp.leftMargin != inset) {
                lp.leftMargin = inset;
                content.setLayoutParams(lp);
            }
        }
        if (docked) return;
        if (rail) {
            overlay.setVisibility(View.VISIBLE);
            overlay.bringToFront();
        } else if (!open) {
            overlay.setVisibility(View.GONE);
        }
        setProgress(open ? 1f : 0f);
    }

    private int visibleWidth() {
        return rail ? (int) (railWidth + (panelWidth() - railWidth) * shown) : panelWidth();
    }

    /** Velikost písma 80–200 % (stejná nabídka jako v Nastavení); po změně se obrazovka postaví znovu. */
    public void showFontDialog() {
        showFontDialog(a, () -> {
            close();
            if (a instanceof MainActivity) ((MainActivity) a).fontChanged();
            else a.recreate();
        });
    }

    public static void showFontDialog(Activity a, Runnable changed) {
        App app = (App) a.getApplication();
        final int[] values = new int[13];
        String[] labels = new String[values.length];
        int selected = 0;
        for (int i = 0; i < values.length; i++) {
            values[i] = 80 + i * 10;
            labels[i] = a.getString(R.string.font_size_value, values[i]);
            if (values[i] == app.prefs.fontPercent()) selected = i;
        }
        new Dialogs.Builder(a)
                .setTitle(R.string.settings_font_size)
                .setSingleChoiceItems(labels, selected, (d, which) -> {
                    d.dismiss();
                    if (values[which] == app.prefs.fontPercent()) return;
                    app.prefs.setFontPercent(values[which]);
                    Ui.toast(a, a.getString(R.string.settings_font_changed));
                    changed.run();
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private LinearLayout row(int icon, String label) {
        LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(Ui.dp(a, 10), Ui.dp(a, 14), Ui.dp(a, 20), Ui.dp(a, 14));
        row.setBackground(Ui.selectableRow(a));
        ImageView img = new ImageView(a);
        img.setImageResource(icon);
        row.addView(img, new LinearLayout.LayoutParams(Ui.dp(a, 24), Ui.dp(a, 24)));
        TextView t = Ui.text(a, label, 16, Ui.WHITE, false);
        LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        tlp.leftMargin = Ui.dp(a, 18);
        row.addView(t, tlp);
        return row;
    }

    /** Zvýrazní v draweru sekci odpovídající právě otevřené obrazovce. */
    private void updateSelection() {
        String sel = host.plugin() != null ? MenuLayout.keyOfPlugin(host.plugin(), PluginRuntime.OVERVIEW)
                : host.tab() >= 0 ? keyOf(host.tab()) : null;
        for (Item item : items) {
            boolean selected = item.key.equals(sel);
            // Vybraná položka: bílý tučný text (8:1) a světle zelená ikona (5,6:1) na zeleném
            // podkladu; dřív zelená na zelené (1,7:1) nebyla čitelná.
            item.icon.setColorFilter(selected ? 0xFFC5E1A5 : 0xFFB8C4CF);
            item.label.setTextColor(Ui.WHITE);
            item.label.setTypeface(Typeface.DEFAULT, selected ? Typeface.BOLD : Typeface.NORMAL);
            item.row.setBackground(selected
                    ? Ui.round(0x447CB342, 0)
                    : Ui.selectableRow(a));
        }
    }

    private static final class Item {
        final LinearLayout row;
        final ImageView icon;
        final TextView label;
        final String key;

        Item(LinearLayout row, ImageView icon, TextView label, String key) {
            this.row = row;
            this.icon = icon;
            this.label = label;
            this.key = key;
        }
    }

    /** Šířka panelu: před prvním rozvržením je getWidth() 0. */
    private int panelWidth() {
        int w = panel.getWidth();
        return w > 0 ? w : width;
    }

    /** Zobrazí vrstvu menu zasunutou (pro animaci nebo tažení prstem). */
    private void showLayer() {
        if (overlay.getVisibility() == View.VISIBLE) return;
        update();
        if (anim != null) anim.cancel();
        overlay.setAlpha(1f);
        setProgress(0f);
        overlay.setVisibility(View.VISIBLE);
        overlay.bringToFront();
    }

    /** 0 = zasunuté, 1 = vysunuté; panel jede za prstem (v pruhu se odkrývá), ztmavení roste. */
    private void setProgress(float p) {
        shown = Math.max(0f, Math.min(1f, p));
        if (rail) {
            panel.setTranslationX(0f);
            panel.setClipBounds(new Rect(0, 0, visibleWidth(), 100000));
            for (View v : fade) v.setAlpha(shown);
            if (railNet != null) railNet.setAlpha(1f - shown);
        } else {
            panel.setClipBounds(null);
            panel.setTranslationX(-panelWidth() * (1f - shown));
            for (View v : fade) v.setAlpha(1f);
            if (railNet != null) railNet.setAlpha(0f);
        }
        scrim.setAlpha(shown);
        scrim.setVisibility(shown > 0f ? View.VISIBLE : View.GONE);
    }

    private float progress() {
        return overlay.getVisibility() == View.VISIBLE ? shown : 0f;
    }

    private void animateTo(float target, long ms) {
        if (anim != null) anim.cancel();
        anim = android.animation.ValueAnimator.ofFloat(shown, target);
        anim.setDuration(ms);
        anim.addUpdateListener(v -> setProgress((Float) v.getAnimatedValue()));
        anim.addListener(new android.animation.AnimatorListenerAdapter() {
            @Override
            public void onAnimationEnd(android.animation.Animator x) {
                if (!open && !rail && shown == 0f) overlay.setVisibility(View.GONE);
            }
        });
        anim.start();
    }

    public void open() {
        Ui.hideKeyboard(a);
        showLayer();
        open = true;
        animateTo(1f, (long) (220 * (1f - progress())) + 60);
    }

    public void close() {
        if (overlay.getVisibility() != View.VISIBLE) return;
        open = false;
        animateTo(0f, (long) (200 * progress()) + 60);
    }

    /**
     * Zůstane menu po zvednutí prstu vysunuté? Platí záměr tažení: stačí třetina cesty nebo švihnutí. Opačným směrem rozhodne švihnutí,
     * jen když se prst opravdu vrátil aspoň o čtvrtinu; zvedaný prst totiž často kousek couvne.
     */
    static boolean settle(boolean opening, float progress, float reached, float vx, float fling) {
        float done = opening ? progress : 1f - progress;
        float back = opening ? reached - progress : progress - reached;
        float v = opening ? vx : -vx;
        boolean finish = v > fling || done > 0.33f && !(v < -fling && back > 0.25f);
        return finish == opening;
    }

    /**
     * Gesto menu: tažení doprava z levé části obrazovky menu vysune, tažení
     * doleva otevřené menu zasune; panel jede za prstem a o konci rozhodne
     * vzdálenost nebo rychlost švihnutí. Svislé posouvání seznamů zůstává.
     */
    public boolean touch(MotionEvent ev, Predicate<MotionEvent> pass) {
        switch (ev.getActionMasked()) {
            case MotionEvent.ACTION_DOWN: {
                drag = 0;
                dragPointer = ev.getPointerId(0);
                dragStartX = ev.getX();
                dragStartY = ev.getY();
                // Samotný okraj nestačí, tažení od něj si bere systém jako „zpět“. Zasunout jde odkudkoli.
                candidate = open || dragStartX <= reach(root, ev.getRawX(), ev.getRawY());
                if (dragVelocity != null) dragVelocity.recycle();
                dragVelocity = VelocityTracker.obtain();
                dragVelocity.addMovement(ev);
                break;
            }
            case MotionEvent.ACTION_MOVE: {
                if (dragVelocity != null) dragVelocity.addMovement(ev);
                int at = ev.findPointerIndex(dragPointer);
                if (at < 0) {
                    if (drag > 0) return true;
                    break;
                }
                float dx = ev.getX(at) - dragStartX;
                float dy = ev.getY(at) - dragStartY;
                if (drag == 0 && candidate) {
                    int slop = ViewConfiguration.get(a).getScaledTouchSlop();
                    boolean horizontal = Math.abs(dx) > slop && Math.abs(dx) > Math.abs(dy) * 1.5f;
                    // Podržení prstu označuje text nebo zprávy, menu ho nebere.
                    boolean held = !open && ev.getEventTime() - ev.getDownTime() > ViewConfiguration.getLongPressTimeout();
                    if (held || Math.abs(dy) > slop && !horizontal) {
                        candidate = false;
                    } else if (horizontal && ((!open && dx > 0) || (open && dx < 0))) {
                        drag = open ? 2 : 1;
                        dragStartX = ev.getX(at);
                        Ui.hideKeyboard(a);
                        showLayer();
                        if (anim != null) anim.cancel();
                        dragStartProgress = progress();
                        dragReached = dragStartProgress;
                        // Obsah pod prstem (seznam, tlačítko) gesto pustí.
                        MotionEvent cancel = MotionEvent.obtain(ev);
                        cancel.setAction(MotionEvent.ACTION_CANCEL);
                        pass.test(cancel);
                        cancel.recycle();
                        return true;
                    }
                }
                if (drag > 0) {
                    setProgress(dragStartProgress + (ev.getX(at) - dragStartX) / panelWidth());
                    dragReached = drag == 1 ? Math.max(dragReached, progress()) : Math.min(dragReached, progress());
                    return true;
                }
                break;
            }
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_CANCEL: {
                if (drag > 0) {
                    float vx = 0f;
                    if (dragVelocity != null) {
                        dragVelocity.addMovement(ev);
                        dragVelocity.computeCurrentVelocity(1000);
                        vx = dragVelocity.getXVelocity(dragPointer);
                    }
                    float fling = ViewConfiguration.get(a).getScaledMinimumFlingVelocity() * 4f;
                    boolean canceled = ev.getActionMasked() == MotionEvent.ACTION_CANCEL;
                    boolean show = settle(drag == 1, progress(), dragReached, canceled ? 0f : vx, fling);
                    drag = 0;
                    candidate = false;
                    if (show) open();
                    else {
                        open = true; // close zasune i rozpracované vysouvání
                        close();
                    }
                    return true;
                }
                candidate = false;
                break;
            }
            default:
                candidate = false; // druhý prst: přiblížení obrázku
                if (drag > 0) return true;
        }
        return pass.test(ev);
    }

    /** Tečka na ikoně Zařízení: některá sada čeká na krok tady. */
    public void updateDot() {
        for (Item i : items) {
            if (!MenuLayout.DEVICES.equals(i.key)) continue;
            boolean on = app.engine.setNeedsMe();
            if (on == (i.icon.getForeground() != null)) return;
            int rest = Ui.dp(a, 13);
            i.icon.setForeground(on ? new android.graphics.drawable.InsetDrawable(Ui.round(Ui.DANGER, Ui.dp(a, 5)), rest, 0, 0, rest) : null);
            i.row.setContentDescription(on ? i.label.getText() + ", " + a.getString(R.string.roster_wait_dot) : null);
        }
    }

    public void update() {
        updateDot();
        updateSelection();
        updateNet();
        name.setText(app.prefs.name());
        int n = app.engine.connectionCount();
        status.setText("ID " + NetInfo.shortId(IdentityStore.get(a).id)
                + (n > 0 ? " · " + a.getString(R.string.net_connections, n) : ""));
    }

    /** Ikony v menu: zelená = kanál je zde zapnutý a připravený. Navázaná spojení ukazují řádky zařízení. */
    public void updateNet() {
        if (lanIcon == null) return;
        boolean lan = app.engine.lanReady();
        boolean blet = app.engine.btReady();
        lanIcon.setColorFilter(lan ? Ui.GREEN : 0xFF8FA3B5);
        btIcon.setColorFilter(blet ? Ui.GREEN : 0xFF8FA3B5);
        if (railLan != null) {
            railLan.setColorFilter(lan ? Ui.GREEN : 0xFF8FA3B5);
            railBt.setColorFilter(blet ? Ui.GREEN : 0xFF8FA3B5);
        }
        if (!netStateKnown || lan != lastLanOn || blet != lastBtOn) {
            netStateKnown = true;
            lastLanOn = lan;
            lastBtOn = blet;
            LogStore.log("Net", "připraveno na tomto zařízení: LAN=" + (lan ? "ano" : "ne")
                    + " BT=" + (blet ? "ano" : "ne") + " | " + app.engine.networkSummary());
        }
    }
}
