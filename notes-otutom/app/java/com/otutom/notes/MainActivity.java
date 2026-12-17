package com.otutom.notes;

import android.Manifest;
import android.app.Activity;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.text.TextUtils;
import android.util.TypedValue;
import android.graphics.Rect;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.VelocityTracker;
import android.view.ViewConfiguration;
import android.view.View;
import android.view.ViewGroup;
import android.widget.BaseAdapter;
import android.widget.Button;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.ScrollView;
import android.widget.Switch;
import android.widget.TextView;

import java.io.File;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Map;

import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Note;
import com.otutom.notes.data.PendingRequest;
import com.otutom.notes.media.AttachmentStore;
import com.otutom.notes.net.Engine;
import com.otutom.notes.net.NetInfo;
import com.otutom.notes.plugin.PluginStore;
import com.otutom.notes.service.NetService;
import com.otutom.notes.service.Notifier;
import com.otutom.notes.ui.CastPanel;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.InviteDialogs;
import com.otutom.notes.ui.Ui;

/** Hlavní obrazovka: zařízení, skupiny, poznámky, fronta a nastavení. */
public final class MainActivity extends BaseActivity implements Bus.Listener {
    private static final int TAB_DEVICES = 0;
    private static final int TAB_GROUPS = 1;
    private static final int TAB_NOTES = 2;
    private static final int TAB_QUEUE = 3;
    private static final int TAB_SETTINGS = 4;
    private static final int TAB_CAST = 5;
    private static final int TAB_TASKS = 6;
    /** Klepnutí na upozornění úkolu. */
    public static final String ACTION_TASK = "com.otutom.notes.TASK";
    private static final int REQ_CAST_FILE = 51;
    static final int REQ_PLUGIN_FILE = 52;
    static final int REQ_PLUGIN_DATA = 53;
    private static final String STATE_PLUGIN = "plugin_data_for";
    /** Doplněk, pro který se právě vybírá soubor s daty. */
    String pluginDataFor;
    public static final String EXTRA_CAST = "cast";
    private CastPanel castPanel;
    private com.otutom.notes.ui.TasksPanel tasksPanel;

    private App app;
    private Prefs prefs;
    private Engine engine;
    private final Handler handler = new Handler(Looper.getMainLooper());

    private FrameLayout root;
    private FrameLayout content;
    private Ui.AppBar bar;
    private int tab;
    private boolean onboarding;
    /** Po recreate (téma, písmo) se vrátíme na stejnou obrazovku. */
    private static int pendingTab = -1;

    private FrameLayout drawerOverlay;
    /** Sloupec pro trvalé menu na širokém displeji. */
    private FrameLayout dockHost;
    private boolean wide;
    private LinearLayout drawerPanel;
    private LinearLayout pluginSections;
    private TextView drawerName;
    private TextView drawerStatus;
    private ImageView lanIcon;
    private ImageView btIcon;
    private boolean netStateKnown;
    private boolean lastLanOn;
    private boolean lastBtOn;
    private boolean drawerOpen;
    private View drawerScrim;
    private int drawerWidth;
    /** Tažení menu prstem: 0 = nic, 1 = vysouvání, 2 = zasouvání, -1 = gesto patří obsahu. */
    private int drawerDrag;
    private boolean drawerCandidate;
    private float dragStartX;
    private float dragStartY;
    private float dragStartProgress;
    private VelocityTracker dragVelocity;
    private final List<DrawerItem> drawerItems = new ArrayList<>();

    private ListView contactsList;
    private List<Contact> contacts = new ArrayList<>();
    private ContactAdapter contactAdapter;
    private ListView groupsList;
    private List<Group> groups = new ArrayList<>();
    private GroupAdapter groupAdapter;
    private android.widget.ImageButton fab;
    private String lastUiRevision;
    private static final String STATE_TAB = "tab";

    // Poznámky
    private String notesNotebookId;

    /** Vybraný sešit si aplikace pamatuje i po zavření. */
    private void selectNotebook(String id) {
        notesNotebookId = id;
        prefs.setLastNotebook(id);
    }
    private String notesQuery = "";
    private String notesTagFilter;
    private boolean notesSearchOpen;
    private LinearLayout notesListBox;
    private EditText notesSearch;
    private String lastNotesRevision;

    // Fronta
    private ListView queueList;
    private final List<com.otutom.notes.data.Message> queueItems = new ArrayList<>();
    private QueueAdapter queueAdapter;
    private String lastQueueRevision;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        if (savedInstanceState != null) pluginDataFor = savedInstanceState.getString(STATE_PLUGIN);
        app = App.get(this);
        prefs = app.prefs;
        notesNotebookId = prefs.lastNotebook();
        engine = app.engine;
        Notifier.init(this);
        if (prefs.onboarded()) {
            buildShell();
            if (savedInstanceState != null) {
                int t = savedInstanceState.getInt(STATE_TAB, -1);
                if (t >= 0) switchTab(t);
            }
        } else {
            showOnboarding();
        }
    }

    @Override
    protected void onSaveInstanceState(Bundle out) {
        super.onSaveInstanceState(out);
        out.putInt(STATE_TAB, tab);
        out.putString(STATE_PLUGIN, pluginDataFor);
    }

    @Override
    protected void onStart() {
        super.onStart();
        Bus.register(this);
        Bus.activityStarted();
    }

    @Override
    protected void onStop() {
        Bus.unregister(this);
        Bus.activityStopped();
        super.onStop();
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (prefs.onboarded()) {
            engine.start();
            if (prefs.serviceEnabled()) NetService.start(this);
            // Po návratu z nastavení Bluetooth obnovíme trvalé kanály.
            engine.applySettings();
            updatePluginSections(); // doplněk mohl přibýt z chatu
            updateDrawerStatus();
            // Po návratu z přidávání kontaktu je potřeba zobrazit nové
            // čekající žádosti i kontakty.
            if (tab == 0) refreshTab();
        }
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        handleIntent();
    }

    @Override
    protected void onTick() {
        if (onboarding || !prefs.onboarded()) return;
        updateNetIndicators();
        if (tab == TAB_CAST && castPanel != null) castPanel.refresh();
        if (tab == TAB_TASKS && tasksPanel != null) tasksPanel.tick();
        if (tab == TAB_QUEUE) {
            String qrev = queueRevision();
            if (!qrev.equals(lastQueueRevision)) {
                lastQueueRevision = qrev;
                loadQueue();
            }
        }
        if (tab == TAB_NOTES) {
            String nrev = app.db.notesRevision();
            if (!nrev.equals(lastNotesRevision)) {
                lastNotesRevision = nrev;
                applyNotesBar();
                renderNotes();
            }
        }
        String rev = app.db.uiRevision();
        if (rev.equals(lastUiRevision)) return;
        lastUiRevision = rev;
        if (drawerOpen) return;
        if (tab == TAB_DEVICES || tab == TAB_GROUPS) refreshTab();
    }

    @Override
    public void onBackPressed() {
        if (drawerOpen) {
            closeDrawer();
        } else if (tab == TAB_TASKS && tasksPanel.back()) {
            return;
        } else if (tab != 0) {
            switchTab(0);
        } else {
            super.onBackPressed();
        }
    }

    // ------------------------------------------------------------------ onboarding

    private void showOnboarding() {
        onboarding = true;
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(Ui.NAVY_DARK);
        scroll.setFillViewport(true);
        LinearLayout box = Ui.linear(this, LinearLayout.VERTICAL);
        box.setGravity(Gravity.CENTER_HORIZONTAL);
        box.setPadding(Ui.dp(this, 28), Ui.dp(this, 52), Ui.dp(this, 28), Ui.dp(this, 32));

        TextView logo = Ui.text(this, "V", 52, Ui.WHITE, true);
        logo.setGravity(Gravity.CENTER);
        android.graphics.drawable.GradientDrawable oval = new android.graphics.drawable.GradientDrawable();
        oval.setShape(android.graphics.drawable.GradientDrawable.OVAL);
        oval.setColor(Ui.GREEN);
        logo.setBackground(oval);
        box.addView(logo, new LinearLayout.LayoutParams(Ui.dp(this, 104), Ui.dp(this, 104)));

        TextView title = Ui.text(this, getString(R.string.onboarding_title), 36, Ui.WHITE, true);
        LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        tlp.topMargin = Ui.dp(this, 18);
        box.addView(title, tlp);

        TextView tagline = Ui.text(this, getString(R.string.app_tagline), 15, 0xFFB8C4CF, false);
        tagline.setGravity(Gravity.CENTER);
        box.addView(tagline);

        TextView lead = Ui.text(this, getString(R.string.onboarding_lead), 18, Ui.WHITE, false);
        lead.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams llp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        llp.topMargin = Ui.dp(this, 34);
        box.addView(lead, llp);

        TextView sub = Ui.text(this, getString(R.string.onboarding_sub), 14, 0xFFB8C4CF, false);
        sub.setGravity(Gravity.CENTER);
        sub.setLineSpacing(Ui.dp(this, 3), 1f);
        LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        slp.topMargin = Ui.dp(this, 8);
        box.addView(sub, slp);

        TextView nameLabel = Ui.text(this, getString(R.string.onboarding_name), 13, 0xFFB8C4CF, true);
        LinearLayout.LayoutParams nlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        nlp.topMargin = Ui.dp(this, 36);
        box.addView(nameLabel, nlp);

        EditText name = Ui.input(this, getString(R.string.onboarding_name_hint),
                android.text.InputType.TYPE_CLASS_TEXT | android.text.InputType.TYPE_TEXT_FLAG_CAP_WORDS);
        name.setText(IdentityStore.defaultName());
        name.setSingleLine(true);
        LinearLayout.LayoutParams elp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        elp.topMargin = Ui.dp(this, 6);
        box.addView(name, elp);

        Button create = Ui.button(this, getString(R.string.onboarding_create), true);
        create.setAllCaps(false);
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        blp.topMargin = Ui.dp(this, 16);
        box.addView(create, blp);

        TextView note = Ui.text(this, getString(R.string.onboarding_note), 12, 0xFF8FA3B5, false);
        note.setGravity(Gravity.CENTER);
        note.setLineSpacing(Ui.dp(this, 2), 1f);
        LinearLayout.LayoutParams ntlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        ntlp.topMargin = Ui.dp(this, 18);
        box.addView(note, ntlp);

        create.setOnClickListener(v -> {
            String n = name.getText().toString().trim();
            if (n.isEmpty()) {
                Ui.toast(this, getString(R.string.onboarding_empty_name));
                return;
            }
            try {
                prefs.setName(n);
                IdentityStore.get(this);
                prefs.setOnboarded(true);
                engine.start();
                if (prefs.serviceEnabled()) NetService.start(this);
                requestNeededPermissions();
                recreate();
            } catch (Throwable t) {
                Ui.toast(this, getString(R.string.error) + ": " + t.getMessage());
            }
        });

        scroll.addView(box);
        setContentView(scroll);
    }

    // ------------------------------------------------------------------ hlavní kostra

    private void buildShell() {
        onboarding = false;
        root = new FrameLayout(this);
        root.setBackgroundColor(Ui.BG);

        // Řada: [trvalé menu na širokém displeji] + [lišta a obsah].
        LinearLayout shellRow = Ui.linear(this, LinearLayout.HORIZONTAL);
        dockHost = new FrameLayout(this);
        dockHost.setVisibility(View.GONE);
        shellRow.addView(dockHost, new LinearLayout.LayoutParams(
                Ui.dp(this, 280), ViewGroup.LayoutParams.MATCH_PARENT));

        LinearLayout main = Ui.linear(this, LinearLayout.VERTICAL);
        bar = Ui.appBar(this, R.drawable.ic_menu, this::openDrawer,
                getString(R.string.app_name), null);
        main.addView(bar.root);

        content = new FrameLayout(this);
        LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f);
        main.addView(content, clp);
        shellRow.addView(main, new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.MATCH_PARENT, 1f));
        root.addView(shellRow, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        // Plovoucí „+“ dole vpravo: přidání kontaktu nebo skupiny.
        fab = new android.widget.ImageButton(this);
        fab.setImageResource(R.drawable.ic_add);
        fab.setColorFilter(Ui.WHITE);
        fab.setScaleType(ImageView.ScaleType.FIT_CENTER);
        fab.setBackground(Ui.round(Ui.GREEN, Ui.dp(this, 28)));
        fab.setElevation(Ui.dp(this, 6));
        int fp = Ui.dp(this, 16);
        fab.setPadding(fp, fp, fp, fp);
        FrameLayout.LayoutParams flp = new FrameLayout.LayoutParams(
                Ui.dp(this, 56), Ui.dp(this, 56));
        flp.gravity = Gravity.BOTTOM | Gravity.END;
        flp.setMargins(0, 0, Ui.dp(this, 20), Ui.dp(this, 20));
        fab.setLayoutParams(flp);
        root.addView(fab);

        buildDrawer();
        applyWideLayout();
        setContentView(root);
        switchTab(prefs.effectiveStartScreen());
        if (pendingTab >= 0) {
            int t = pendingTab;
            pendingTab = -1;
            switchTab(t);
        }
        handleIntent();
        requestNeededPermissions();
    }

    private void requestNeededPermissions() {
        List<String> p = new ArrayList<>();
        if (Build.VERSION.SDK_INT >= 33
                && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            p.add(Manifest.permission.POST_NOTIFICATIONS);
        }
        if (Build.VERSION.SDK_INT >= 31) {
            if (checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT)
                    != PackageManager.PERMISSION_GRANTED) {
                p.add(Manifest.permission.BLUETOOTH_CONNECT);
            }
            if (checkSelfPermission(Manifest.permission.BLUETOOTH_SCAN)
                    != PackageManager.PERMISSION_GRANTED) {
                p.add(Manifest.permission.BLUETOOTH_SCAN);
            }
            if (checkSelfPermission(Manifest.permission.BLUETOOTH_ADVERTISE)
                    != PackageManager.PERMISSION_GRANTED) {
                p.add(Manifest.permission.BLUETOOTH_ADVERTISE);
            }
        } else if (checkSelfPermission(Manifest.permission.ACCESS_FINE_LOCATION)
                != PackageManager.PERMISSION_GRANTED) {
            // Do Androidu 12 skenování BLE vyžaduje polohu.
            p.add(Manifest.permission.ACCESS_FINE_LOCATION);
        }
        if (Build.VERSION.SDK_INT <= 28
                && checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED) {
            p.add(Manifest.permission.WRITE_EXTERNAL_STORAGE);
        }
        if (!p.isEmpty()) requestPermissions(p.toArray(new String[0]), 100);
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == 100) engine.applySettings();
    }

    private void switchTab(int t) {
        if (content == null) return;
        if (t == TAB_DEVICES || t == TAB_GROUPS) prefs.setLastTab(t);
        tab = t;
        content.removeAllViews();
        bar.actions.removeAllViews();
        // Nadpis je ve výchozím stavu neklikatelný; poznámky si ho zpřístupní.
        bar.titleBox.setOnClickListener(null);
        bar.titleBox.setClickable(false);
        closeDrawer();
        if (t == TAB_DEVICES) {
            bar.setTitle(getString(R.string.contacts), null);
            fab.setVisibility(View.VISIBLE);
            fab.setImageResource(R.drawable.ic_add);
            fab.setContentDescription(getString(R.string.add_contact));
            fab.setOnClickListener(v ->
                    startActivity(new Intent(this, AddContactActivity.class)));
            content.addView(buildContacts());
        } else if (t == TAB_GROUPS) {
            bar.setTitle(getString(R.string.groups), null);
            bar.addAction(this, R.drawable.ic_search, getString(R.string.search),
                    () -> startActivity(new Intent(this, SearchActivity.class)));
            fab.setVisibility(View.VISIBLE);
            fab.setImageResource(R.drawable.ic_add);
            fab.setContentDescription(getString(R.string.new_group));
            fab.setOnClickListener(v ->
                    startActivity(new Intent(this, NewGroupActivity.class)));
            content.addView(buildGroups());
        } else if (t == TAB_NOTES) {
            applyNotesBar();
            fab.setVisibility(View.VISIBLE);
            fab.setImageResource(R.drawable.ic_add);
            fab.setContentDescription(getString(R.string.note_new));
            fab.setOnClickListener(v -> newNoteFlow());
            content.addView(buildNotes());
        } else if (t == TAB_QUEUE) {
            bar.setTitle(getString(R.string.nav_queue), null);
            fab.setVisibility(View.GONE);
            content.addView(buildQueue());
        } else if (t == TAB_CAST) {
            bar.setTitle(getString(R.string.nav_cast), null);
            fab.setImageResource(R.drawable.ic_add);
            fab.setContentDescription(getString(R.string.cast_add));
            fab.setOnClickListener(v -> castPanel.add());
            castPanel = new CastPanel(this, this::pickCastFile, this::updateCastFab);
            updateCastFab();
            content.addView(castPanel.view());
        } else if (t == TAB_TASKS) {
            fab.setImageResource(R.drawable.ic_add);
            fab.setContentDescription(getString(R.string.task_new));
            fab.setOnClickListener(v -> tasksPanel.addNew());
            tasksPanel = null;
            tasksPanel = new com.otutom.notes.ui.TasksPanel(this, this::updateTasksBar);
            updateTasksBar();
            content.addView(tasksPanel.view());
        } else {
            bar.setTitle(getString(R.string.settings), null);
            fab.setVisibility(View.GONE);
            content.addView(buildSettings());
        }
        updateDrawerSelection();
        updateDrawerStatus();
    }

    /** Znovu postaví Nastavení, pokud je otevřené (změnil se seznam doplňků). */
    void refreshSettings() {
        updatePluginSections();
        if (tab == TAB_SETTINGS) switchTab(TAB_SETTINGS);
    }

    private void updateTasksBar() {
        if (tab != TAB_TASKS || tasksPanel == null) return;
        fab.setVisibility(tasksPanel.selecting() ? View.GONE : View.VISIBLE);
        bar.actions.removeAllViews();
        bar.setTitle(tasksPanel.title(), null);
        if (tasksPanel.agenda()) return;
        bar.addAction(this, R.drawable.ic_device_add, getString(R.string.plugin_share), tasksPanel::shareProject);
        bar.addAction(this, R.drawable.ic_unfold, getString(R.string.task_fold_all), tasksPanel::foldAll);
        bar.addAction(this, R.drawable.ic_more, getString(R.string.task_project_menu), tasksPanel::projectMenu);
    }

    private void updateCastFab() {
        if (tab == TAB_CAST) fab.setVisibility(castPanel.running() ? View.VISIBLE : View.GONE);
    }

    private void pickCastFile() {
        Intent i = new Intent(Intent.ACTION_GET_CONTENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*");
        try {
            startActivityForResult(i, REQ_CAST_FILE);
        } catch (RuntimeException e) {
            Ui.toast(this, getString(R.string.no_app_for_file));
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == REQ_PLUGIN_FILE && resultCode == RESULT_OK && data != null && data.getData() != null) {
            PluginSettings.install(this, data.getData());
            return;
        }
        if (requestCode == REQ_PLUGIN_DATA && resultCode == RESULT_OK && data != null && data.getData() != null) {
            PluginSettings.importData(this, pluginDataFor, data.getData());
            return;
        }
        if (requestCode != REQ_CAST_FILE || resultCode != RESULT_OK || data == null || data.getData() == null) return;
        // Systém mohl obrazovku mezitím zahodit a postavit znovu na jiné sekci.
        if (castPanel == null) switchTab(TAB_CAST);
        if (castPanel != null) castPanel.filePicked(data.getData());
    }

    private void refreshTab() {
        if (onboarding || content == null) return;
        if (tab == TAB_NOTES) {
            String rev = app.db.notesRevision();
            if (!rev.equals(lastNotesRevision)) {
                lastNotesRevision = rev;
                switchTab(TAB_NOTES);
            }
        } else if (tab == TAB_QUEUE) {
            String rev = queueRevision();
            if (!rev.equals(lastQueueRevision)) {
                lastQueueRevision = rev;
                switchTab(TAB_QUEUE);
            }
        } else if (tab == TAB_TASKS) {
            // Synchronizace posílá změny po jedné, překreslí se až všechny.
            if (tasksPanel != null) tasksPanel.refreshSoon();
        } else if (tab == TAB_DEVICES || tab == TAB_GROUPS) {
            int t = tab;
            switchTab(t);
        }
    }

    // ------------------------------------------------------------------ kontakty

    private View buildContacts() {
        LinearLayout wrap = Ui.linear(this, LinearLayout.VERTICAL);
        List<PendingRequest> reqs = app.db.getPendingRequests();
        List<Contact> pendingOut = app.db.getPendingContacts();
        if (!reqs.isEmpty() || !pendingOut.isEmpty()) {
            wrap.addView(pendingBanner(reqs, pendingOut));
        }

        FrameLayout holder = new FrameLayout(this);
        contacts = app.db.getDeviceList();
        contactsList = new ListView(this);
        contactsList.setBackgroundColor(Ui.BG);
        contactsList.setDivider(new ColorDrawable(Ui.DIVIDER));
        contactsList.setDividerHeight(1);
        contactsList.setCacheColorHint(0);
        contactsList.setClipToPadding(false);
        contactsList.setPadding(0, 0, 0, Ui.dp(this, 88));
        contactAdapter = new ContactAdapter();
        contactsList.setAdapter(contactAdapter);
        View empty = emptyState(R.drawable.ic_contacts, getString(R.string.no_contacts),
                getString(R.string.no_contacts_hint), getString(R.string.add_contact),
                () -> startActivity(new Intent(this, AddContactActivity.class)));
        holder.addView(contactsList, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        holder.addView(empty, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        contactsList.setEmptyView(empty);
        contactsList.setOnItemClickListener((parent, view, position, id) -> {
            Contact c = contacts.get(position);
            openChat(c.id, false);
        });
        contactsList.setOnItemLongClickListener((parent, view, position, id) -> {
            contactMenu(contacts.get(position));
            return true;
        });
        wrap.addView(holder, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        return wrap;
    }

    private View pendingBanner(List<PendingRequest> reqs, List<Contact> pendingOut) {
        LinearLayout box = Ui.card(this);
        box.setBackground(Ui.rounded(this, Ui.GREEN_LIGHT, 0, 14, 0));
        if (!reqs.isEmpty()) {
            TextView title = Ui.text(this, getString(R.string.contact_request_count, reqs.size()),
                    15, Ui.GREEN_DARK, true);
            box.addView(title);
        }
        for (PendingRequest r : reqs) {
            LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(0, Ui.dp(this, 10), 0, 0);
            row.addView(Ui.avatar(this, r.name, 40));
            LinearLayout col = Ui.linear(this, LinearLayout.VERTICAL);
            TextView n = Ui.text(this, r.name == null ? NetInfo.shortId(r.peerId) : r.name,
                    15, Ui.TEXT, true);
            String check = com.otutom.notes.net.Engine.qrCheckCode(
                    com.otutom.notes.IdentityStore.get(this).pub, r.pub);
            TextView s = Ui.text(this, getString(R.string.contact_request_incoming,
                    r.name == null ? NetInfo.shortId(r.peerId) : r.name)
                    + (check == null ? "" : " · " + getString(R.string.check_code_short,
                    check.substring(0, 3) + " " + check.substring(3))), 12, Ui.TEXT2, false);
            col.addView(n);
            col.addView(s);
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            clp.leftMargin = Ui.dp(this, 10);
            row.addView(col, clp);
            TextView accept = Ui.text(this, getString(R.string.accept), 13, Ui.GREEN_DARK, true);
            accept.setPadding(Ui.dp(this, 10), Ui.dp(this, 8), Ui.dp(this, 10), Ui.dp(this, 8));
            accept.setBackground(Ui.selectable(this));
            accept.setOnClickListener(v -> engine.acceptRequest(r.peerId));
            TextView decline = Ui.text(this, getString(R.string.decline), 13, Ui.DANGER, false);
            decline.setPadding(Ui.dp(this, 10), Ui.dp(this, 8), Ui.dp(this, 10), Ui.dp(this, 8));
            decline.setBackground(Ui.selectable(this));
            decline.setOnClickListener(v -> engine.declineRequest(r.peerId));
            row.addView(accept);
            row.addView(decline);
            box.addView(row);
        }
        if (!pendingOut.isEmpty()) {
            TextView outTitle = Ui.text(this,
                    getString(R.string.pending_outgoing_title, pendingOut.size()),
                    15, Ui.GREEN_DARK, true);
            outTitle.setPadding(0, Ui.dp(this, reqs.isEmpty() ? 0 : 12), 0, 0);
            box.addView(outTitle);
            for (Contact c : pendingOut) {
                LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
                row.setGravity(Gravity.CENTER_VERTICAL);
                row.setPadding(0, Ui.dp(this, 10), 0, 0);
                row.addView(Ui.avatar(this, c.name, 40));
                LinearLayout col = Ui.linear(this, LinearLayout.VERTICAL);
                TextView n = Ui.text(this, c.name, 15, Ui.TEXT, true);
                TextView s = Ui.text(this,
                        getString(R.string.pending_outgoing_wait),
                        12, Ui.TEXT2, false);
                col.addView(n);
                col.addView(s);
                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                        ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                clp.leftMargin = Ui.dp(this, 10);
                row.addView(col, clp);
                TextView cancel = Ui.text(this, getString(R.string.cancel), 13, Ui.DANGER, false);
                cancel.setPadding(Ui.dp(this, 10), Ui.dp(this, 8),
                        Ui.dp(this, 10), Ui.dp(this, 8));
                cancel.setBackground(Ui.selectable(this));
                cancel.setOnClickListener(v -> Dialogs.confirm(this,
                        getString(R.string.cancel), getString(R.string.pending_cancel_q, c.name),
                        getString(R.string.cancel), () -> engine.deleteContact(c.id)));
                row.addView(cancel);
                box.addView(row);
            }
        }
        return box;
    }

    private void contactMenu(Contact c) {
        String[] items = {getString(R.string.rename_contact), getString(R.string.device_title),
                getString(R.string.access), getString(R.string.delete_contact)};
        new Dialogs.Builder(this)
                .setTitle(c.name)
                .setItems(items, (d, which) -> {
                    if (which == 0) {
                        Dialogs.prompt(this, getString(R.string.rename_contact),
                                getString(R.string.contact_name), c.name, false, false, text -> {
                                    if (!text.isEmpty()) {
                                        app.db.updateContactName(c.id, text);
                                        refreshTab();
                                    }
                                });
                    } else if (which == 1) {
                        com.otutom.notes.ui.DeviceDialog.show(this, c.id);
                    } else if (which == 2) {
                        com.otutom.notes.ui.AccessDialog.show(this, c.id);
                    } else {
                        Dialogs.confirm(this, getString(R.string.delete_contact),
                                getString(R.string.delete_contact_q, c.name),
                                getString(R.string.delete), () -> engine.deleteContact(c.id));
                    }
                })
                .show();
    }

    // ------------------------------------------------------------------ skupiny

    private View buildGroups() {
        FrameLayout holder = new FrameLayout(this);
        groups = app.db.getGroups(0);
        groupsList = new ListView(this);
        groupsList.setBackgroundColor(Ui.BG);
        groupsList.setDivider(new ColorDrawable(Ui.DIVIDER));
        groupsList.setDividerHeight(1);
        groupsList.setCacheColorHint(0);
        groupsList.setClipToPadding(false);
        groupsList.setPadding(0, 0, 0, Ui.dp(this, 88));
        groupAdapter = new GroupAdapter();
        groupsList.setAdapter(groupAdapter);
        View empty = emptyState(R.drawable.ic_groups, getString(R.string.no_groups),
                getString(R.string.no_groups_hint), getString(R.string.new_group),
                () -> startActivity(new Intent(this, NewGroupActivity.class)));
        holder.addView(groupsList, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        holder.addView(empty, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        groupsList.setEmptyView(empty);
        groupsList.setOnItemClickListener((parent, view, position, id) ->
                openChat(groups.get(position).id, true));
        groupsList.setOnItemLongClickListener((parent, view, position, id) -> {
            groupMenu(groups.get(position));
            return true;
        });
        return holder;
    }

    private void groupMenu(Group g) {
        String[] items = {getString(R.string.group_members), getString(R.string.rename_group),
                getString(R.string.leave_group)};
        new Dialogs.Builder(this)
                .setTitle(g.name)
                .setItems(items, (d, which) -> {
                    if (which == 1) {
                        Dialogs.prompt(this, getString(R.string.rename_group),
                                getString(R.string.group_name), g.name, false, false, text -> {
                                    try {
                                        engine.renameGroup(g.id, text);
                                        Ui.toast(this, getString(R.string.group_renamed));
                                    } catch (Throwable t) {
                                        Ui.toast(this, t.getMessage());
                                    }
                                });
                    } else if (which == 2) {
                        Dialogs.confirm(this, getString(R.string.leave_group),
                                getString(R.string.leave_group_q, g.name),
                                getString(R.string.leave_group), () -> engine.leaveGroup(g.id));
                    } else {
                        showMembers(g.id);
                    }
                })
                .show();
    }

    private void showMembers(String groupId) {
        com.otutom.notes.ui.MembersDialog.show(this, groupId);
    }

    private void showMembersOld(String groupId) {
        Group g = app.db.getGroup(groupId);
        if (g == null) return;
        List<com.otutom.notes.data.Member> members = app.db.getActiveMembers(groupId);
        StringBuilder sb = new StringBuilder();
        for (com.otutom.notes.data.Member m : members) {
            boolean self = m.peerId.equals(IdentityStore.get(this).id);
            sb.append("• ").append(m.name == null || m.name.isEmpty() ? NetInfo.shortId(m.peerId) : m.name);
            if (self) sb.append(" (").append(getString(R.string.group_you)).append(')');
            if (m.status == com.otutom.notes.core.Protocol.MEMBER_INVITED) {
                sb.append(" – ").append(getString(R.string.member_pending));
            } else if (engine.isOnline(m.peerId)) {
                sb.append(" – ").append(getString(R.string.member_online));
            }
            sb.append('\n');
        }
        sb.append('\n').append(getString(g.notebook()
                ? R.string.note_members_hint : R.string.group_history_note));
        Dialogs.scrollInfo(this, getString(g.notebook()
                ? R.string.notebook_members : R.string.group_members), sb.toString());
    }

    // ------------------------------------------------------------------ poznámky

    /** Horní lišta poznámek: název sešitu s rozbalením, řazení, rozvržení, štítky, hledání a menu. */
    private void applyNotesBar() {
        // Lišta se obnovuje i při změně revize poznámek, ne jen při přepnutí
        // karty – staré akce musí zmizet, jinak se ikony kupí.
        bar.actions.removeAllViews();
        Group nb = notesNotebookId == null ? null : app.db.getGroup(notesNotebookId);
        if (nb != null && !nb.notebook()) nb = null;
        if (nb == null) selectNotebook(null);
        String title = (nb == null ? getString(R.string.notes) : nb.name) + " ▾";
        bar.setTitle(title, getString(R.string.note_count, app.db.countNotes(notesNotebookId)));
        bar.titleBox.setClickable(true);
        bar.titleBox.setBackground(Ui.selectable(this));
        bar.titleBox.setOnClickListener(v -> showNotebookChooser());

        bar.addAction(this, R.drawable.ic_sort, getString(R.string.notes_sort),
                this::showNotesSort);
        bar.addAction(this, prefs.notesGrid() ? R.drawable.ic_list : R.drawable.ic_grid,
                getString(R.string.notes_layout), this::toggleNotesLayout);
        bar.addAction(this, R.drawable.ic_tag, getString(R.string.notes_filter_tag),
                this::showNotesTags);
        bar.addAction(this, R.drawable.ic_search, getString(R.string.search),
                this::toggleNotesSearch);
        bar.addAction(this, R.drawable.ic_more, getString(R.string.notebook_menu),
                this::showNotesMenu);
    }

    private View buildNotes() {
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(Ui.BG);
        LinearLayout wrap = Ui.linear(this, LinearLayout.VERTICAL);

        if (notesSearchOpen) {
            notesSearch = Ui.singleLineInput(this, getString(R.string.notes_search_hint));
            notesSearch.setText(notesQuery);
            notesSearch.setSelection(notesSearch.getText().length());
            LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            int pad = Ui.dp(this, 12);
            slp.setMargins(pad, Ui.dp(this, 10), pad, 0);
            wrap.addView(notesSearch, slp);
        } else {
            notesSearch = null;
        }

        if (notesTagFilter != null && !notesTagFilter.isEmpty()) {
            LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(Ui.dp(this, 14), Ui.dp(this, 10), Ui.dp(this, 14), 0);
            TextView chip = Ui.chip(this, "🏷 " + notesTagFilter, false);
            row.addView(chip);
            TextView clear = Ui.text(this, " ✕", 14, Ui.TEXT2, true);
            clear.setPadding(Ui.dp(this, 8), Ui.dp(this, 4), Ui.dp(this, 8), Ui.dp(this, 4));
            clear.setBackground(Ui.selectable(this));
            clear.setOnClickListener(v -> {
                notesTagFilter = null;
                switchTab(TAB_NOTES);
            });
            row.addView(clear);
            wrap.addView(row);
        }

        notesListBox = Ui.linear(this, LinearLayout.VERTICAL);
        notesListBox.setPadding(Ui.dp(this, 12), Ui.dp(this, 10), Ui.dp(this, 12),
                Ui.dp(this, 92));
        wrap.addView(notesListBox, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        scroll.addView(wrap, new ScrollView.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        renderNotes();
        lastNotesRevision = app.db.notesRevision();

        if (notesSearch != null) {
            notesSearch.addTextChangedListener(new android.text.TextWatcher() {
                @Override public void beforeTextChanged(CharSequence s, int a, int b, int c) {}
                @Override public void onTextChanged(CharSequence s, int a, int b, int c) {}
                @Override public void afterTextChanged(android.text.Editable e) {
                    notesQuery = e == null ? "" : e.toString().trim();
                    renderNotes();
                }
            });
            notesSearch.requestFocus();
        }
        return scroll;
    }

    private void renderNotes() {
        if (notesListBox == null) return;
        notesListBox.removeAllViews();
        boolean grid = prefs.notesGrid();
        List<Note> notes = app.db.getNotes(notesNotebookId, notesQuery, notesTagFilter,
                prefs.notesAlphabetical(), 400);
        if (notes.isEmpty()) {
            int action = app.db.getGroups(1).isEmpty()
                    ? R.string.create_notebook : R.string.note_new;
            notesListBox.addView(emptyState(R.drawable.ic_notes,
                    getString(R.string.notes_empty), getString(R.string.notes_empty_hint),
                    getString(action), this::newNoteFlow));
            return;
        }
        Map<String, List<String>> tags = app.db.getNoteTagsFor(notesNotebookId);
        LinearLayout gridRow = null;
        for (int i = 0; i < notes.size(); i++) {
            Note n = notes.get(i);
            LinearLayout card = noteCard(n, tags.get(n.id), grid);
            if (grid) {
                if (i % 2 == 0) {
                    gridRow = Ui.linear(this, LinearLayout.HORIZONTAL);
                    notesListBox.addView(gridRow, new LinearLayout.LayoutParams(
                            ViewGroup.LayoutParams.MATCH_PARENT,
                            ViewGroup.LayoutParams.WRAP_CONTENT));
                }
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0,
                        ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                lp.rightMargin = Ui.dp(this, 5);
                lp.leftMargin = Ui.dp(this, 5);
                gridRow.addView(card, lp);
            } else {
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT,
                        ViewGroup.LayoutParams.WRAP_CONTENT);
                lp.bottomMargin = Ui.dp(this, 8);
                notesListBox.addView(card, lp);
            }
        }
        if (grid && notes.size() % 2 == 1 && gridRow != null) {
            View filler = new View(this);
            gridRow.addView(filler, new LinearLayout.LayoutParams(0, 1, 1f));
        }
    }

    private LinearLayout noteCard(Note n, List<String> tags, boolean grid) {
        LinearLayout card = Ui.card(this);
        card.setBackground(Ui.rounded(this, Ui.CARD, Ui.DIVIDER, 12, 1));
        card.setPadding(Ui.dp(this, 14), Ui.dp(this, 12), Ui.dp(this, 14), Ui.dp(this, 12));
        if (grid) card.setMinimumHeight(Ui.dp(this, 128));
        String title = n.title == null || n.title.trim().isEmpty()
                ? getString(R.string.note_untitled) : n.title;
        TextView t = Ui.text(this, title, 16, Ui.TEXT, true);
        t.setMaxLines(grid ? 2 : 1);
        t.setEllipsize(TextUtils.TruncateAt.END);
        card.addView(t);

        String preview = com.otutom.notes.ui.NoteMarkup.plain(n.content);
        if (!preview.isEmpty()) {
            TextView p = Ui.text(this, preview, 13, Ui.TEXT2, false);
            p.setMaxLines(grid ? 3 : 2);
            p.setEllipsize(TextUtils.TruncateAt.END);
            LinearLayout.LayoutParams plp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            plp.topMargin = Ui.dp(this, 5);
            card.addView(p, plp);
        }
        if (tags != null && !tags.isEmpty()) {
            TextView tag = Ui.text(this, "🏷 " + TextUtils.join(", ", tags), 11,
                    Ui.GREEN_DARK, false);
            tag.setSingleLine(true);
            tag.setEllipsize(TextUtils.TruncateAt.END);
            LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            tlp.topMargin = Ui.dp(this, 6);
            card.addView(tag, tlp);
        }
        StringBuilder meta = new StringBuilder();
        if (notesNotebookId == null) {
            Group nb = app.db.getGroup(n.notebookId);
            if (nb != null) meta.append(nb.name).append(" · ");
        }
        String author = n.authorName == null || n.authorName.isEmpty()
                ? getString(R.string.group_you) : n.authorName;
        meta.append(author).append(" · ").append(Ui.listTime(n.updated));
        TextView m = Ui.text(this, meta.toString(), 11, Ui.TEXT2, false);
        m.setSingleLine(true);
        m.setEllipsize(TextUtils.TruncateAt.END);
        LinearLayout.LayoutParams mlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        mlp.topMargin = Ui.dp(this, 7);
        card.addView(m, mlp);

        card.setOnClickListener(v -> openNoteEditor(n.id, n.notebookId));
        card.setOnLongClickListener(v -> {
            noteCardMenu(n);
            return true;
        });
        return card;
    }

    private void noteCardMenu(Note n) {
        String[] items = {getString(R.string.note_tags_edit), getString(R.string.delete)};
        new Dialogs.Builder(this)
                .setTitle(n.title == null || n.title.trim().isEmpty()
                        ? getString(R.string.note_untitled) : n.title)
                .setItems(items, (d, which) -> {
                    if (which == 0) {
                        List<String> tags = app.db.getNoteTags(n.id);
                        Dialogs.prompt(this, getString(R.string.note_tags),
                                getString(R.string.note_tags_hint),
                                TextUtils.join(", ", tags), false, false, text -> {
                                    List<String> parsed = new ArrayList<>();
                                    if (text != null) {
                                        for (String part : text.split(",")) {
                                            String tag = part.trim();
                                            if (!tag.isEmpty()) parsed.add(tag);
                                        }
                                    }
                                    app.db.setNoteTags(n.id, parsed);
                                    switchTab(TAB_NOTES);
                                });
                    } else {
                        Dialogs.confirm(this, getString(R.string.delete),
                                getString(R.string.note_delete_q), getString(R.string.delete),
                                () -> {
                                    app.engine.deleteNote(n);
                                    switchTab(TAB_NOTES);
                                });
                    }
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private void openNoteEditor(String noteId, String notebookId) {
        Intent i = new Intent(this, NoteActivity.class);
        i.putExtra(NoteActivity.EXTRA_NOTEBOOK, notebookId);
        if (noteId != null) i.putExtra(NoteActivity.EXTRA_NOTE, noteId);
        startActivity(i);
    }

    private void newNoteFlow() {
        List<Group> notebooks = app.db.getGroups(1);
        if (notebooks.isEmpty()) {
            createNotebookDialog();
            return;
        }
        String notebookId = notesNotebookId;
        if (notebookId != null && app.db.getGroup(notebookId) != null) {
            openNoteEditor(null, notebookId);
            return;
        }
        if (notebooks.size() == 1) {
            openNoteEditor(null, notebooks.get(0).id);
            return;
        }
        String[] names = new String[notebooks.size()];
        for (int i = 0; i < notebooks.size(); i++) names[i] = notebooks.get(i).name;
        new Dialogs.Builder(this)
                .setTitle(R.string.note_notebooks)
                .setItems(names, (d, which) ->
                        openNoteEditor(null, notebooks.get(which).id))
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    /** Výběr sešitu: nahoře všechny a přidání, u každého sešitu úprava. */
    private void showNotebookChooser() {
        LinearLayout box = Ui.linear(this, LinearLayout.VERTICAL);
        box.setPadding(Ui.dp(this, 8), 0, Ui.dp(this, 8), 0);
        Dialogs.Box[] shown = new Dialogs.Box[1];
        box.addView(notebookRow(shown, R.drawable.ic_book, getString(R.string.all_notebooks), notesNotebookId == null,
                () -> openNotebook(null), R.drawable.ic_add, R.string.add_notebook, this::createNotebookDialog));
        box.addView(Ui.divider(this, Ui.DIVIDER, 1));
        for (Group g : app.db.getGroups(1)) {
            box.addView(notebookRow(shown, R.drawable.ic_notes, g.name, g.id.equals(notesNotebookId),
                    () -> openNotebook(g.id), R.drawable.ic_edit, R.string.edit_notebook, () -> editNotebookDialog(g)));
        }
        ScrollView sv = new ScrollView(this);
        sv.addView(box);
        shown[0] = new Dialogs.Builder(this).setTitle(R.string.note_notebooks).setView(sv)
                .setNegativeButton(R.string.close, null).show();
    }

    private void openNotebook(String id) {
        selectNotebook(id);
        switchTab(TAB_NOTES);
    }

    private View notebookRow(Dialogs.Box[] shown, int icon, String name, boolean on, Runnable open, int linkIcon, int link, Runnable run) {
        LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setMinimumHeight(Ui.dp(this, 52));
        row.setPadding(Ui.dp(this, 12), 0, 0, 0);
        row.setBackground(Ui.selectableRow(this));
        ImageView img = new ImageView(this);
        img.setImageResource(icon);
        img.setColorFilter(on ? Ui.GREEN_DARK : Ui.TEXT2);
        row.addView(img, new LinearLayout.LayoutParams(Ui.dp(this, 24), Ui.dp(this, 24)));
        TextView t = Ui.text(this, name, 16, on ? Ui.GREEN_DARK : Ui.TEXT, on);
        t.setPadding(Ui.dp(this, 12), Ui.dp(this, 6), Ui.dp(this, 8), Ui.dp(this, 6));
        row.addView(t, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        LinearLayout l = Ui.linear(this, LinearLayout.HORIZONTAL);
        l.setGravity(Gravity.CENTER_VERTICAL);
        l.setMinimumHeight(Ui.dp(this, 48));
        l.setPadding(Ui.dp(this, 10), 0, Ui.dp(this, 10), 0);
        l.setBackground(Ui.selectableRow(this));
        ImageView li = new ImageView(this);
        li.setImageResource(linkIcon);
        li.setColorFilter(Ui.GREEN_DARK);
        l.addView(li, new LinearLayout.LayoutParams(Ui.dp(this, 18), Ui.dp(this, 18)));
        TextView lt = Ui.text(this, getString(link), 15, Ui.GREEN_DARK, true);
        lt.setPadding(Ui.dp(this, 6), 0, 0, 0);
        l.addView(lt);
        row.addView(l);
        row.setOnClickListener(v -> {
            shown[0].dismiss();
            open.run();
        });
        l.setOnClickListener(v -> {
            shown[0].dismiss();
            run.run();
        });
        return row;
    }

    private void createNotebookDialog() {
        Dialogs.prompt(this, getString(R.string.create_notebook),
                getString(R.string.notebook_name_hint), "", false, false, text -> {
                    final String name = text == null ? "" : text.trim();
                    if (name.isEmpty()) {
                        Ui.toast(this, getString(R.string.notebook_name_empty));
                        return;
                    }
                    final List<Contact> contacts = app.db.getContacts();
                    if (contacts.isEmpty()) {
                        createNotebook(name, new ArrayList<>());
                        return;
                    }
                    String[] names = new String[contacts.size()];
                    for (int i = 0; i < contacts.size(); i++) names[i] = contacts.get(i).name;
                    final boolean[] checked = new boolean[contacts.size()];
                    new Dialogs.Builder(this)
                            .setTitle(R.string.invite_members)
                            .setMultiChoiceItems(names, checked,
                                    (d, which, isChecked) -> checked[which] = isChecked)
                            .setPositiveButton(R.string.create_notebook, (d, w) -> {
                                List<String> selected = new ArrayList<>();
                                for (int i = 0; i < contacts.size(); i++) {
                                    if (checked[i]) selected.add(contacts.get(i).id);
                                }
                                createNotebook(name, selected);
                            })
                            .setNegativeButton(R.string.cancel, null)
                            .show();
                });
    }

    private void createNotebook(String name, List<String> contactIds) {
        try {
            Group g = engine.createNotebook(name, contactIds);
            selectNotebook(g == null ? null : g.id);
            Ui.toast(this, getString(R.string.notebook_created));
            switchTab(TAB_NOTES);
        } catch (Throwable t) {
            Ui.toast(this, getString(R.string.error) + ": " + t.getMessage());
        }
    }

    private void editNotebookDialog(Group nb) {
        String[] items = {getString(R.string.rename_notebook),
                getString(R.string.delete_notebook)};
        new Dialogs.Builder(this)
                .setTitle(nb.name)
                .setItems(items, (d, which) -> {
                    if (which == 0) {
                        Dialogs.prompt(this, getString(R.string.rename_notebook),
                                getString(R.string.notebook_name), nb.name, false, false,
                                text -> {
                                    try {
                                        engine.renameNotebook(nb.id, text);
                                        Ui.toast(this, getString(R.string.notebook_renamed));
                                        switchTab(TAB_NOTES);
                                    } catch (Throwable t) {
                                        Ui.toast(this, t.getMessage());
                                    }
                                });
                    } else {
                        Dialogs.confirm(this, getString(R.string.delete_notebook),
                                getString(R.string.delete_notebook_q, nb.name),
                                getString(R.string.delete), () -> {
                                    engine.leaveGroup(nb.id);
                                    if (nb.id.equals(notesNotebookId)) selectNotebook(null);
                                    switchTab(TAB_NOTES);
                                });
                    }
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private Group requireNotebook() {
        Group nb = notesNotebookId == null ? null : app.db.getGroup(notesNotebookId);
        if (nb == null) {
            Ui.toast(this, getString(R.string.notes_no_notebook));
            return null;
        }
        return nb;
    }

    private void showNotesSort() {
        String[] items = {getString(R.string.notes_sort_edited),
                getString(R.string.notes_sort_alpha)};
        int selected = prefs.notesAlphabetical() ? 1 : 0;
        new Dialogs.Builder(this)
                .setTitle(R.string.notes_sort)
                .setSingleChoiceItems(items, selected, (d, which) -> {
                    prefs.setNotesAlphabetical(which == 1);
                    d.dismiss();
                    switchTab(TAB_NOTES);
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private void toggleNotesLayout() {
        prefs.setNotesGrid(!prefs.notesGrid());
        switchTab(TAB_NOTES);
    }

    private void toggleNotesSearch() {
        notesSearchOpen = !notesSearchOpen;
        if (!notesSearchOpen) notesQuery = "";
        switchTab(TAB_NOTES);
    }

    private void showNotesTags() {
        List<String> tags = app.db.getAllNoteTags();
        if (tags.isEmpty()) {
            Ui.toast(this, getString(R.string.notes_no_tags));
            return;
        }
        String[] items = new String[tags.size() + 1];
        items[0] = getString(R.string.notes_all_tags);
        for (int i = 0; i < tags.size(); i++) items[i + 1] = tags.get(i);
        new Dialogs.Builder(this)
                .setTitle(R.string.notes_filter_tag)
                .setItems(items, (d, which) -> {
                    notesTagFilter = which == 0 ? null : tags.get(which - 1);
                    switchTab(TAB_NOTES);
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private void showNotesMenu() {
        String[] items = {getString(R.string.notebook_members),
                getString(R.string.invite_members), getString(R.string.leave_notebook)};
        new Dialogs.Builder(this)
                .setTitle(R.string.notebook_menu)
                .setItems(items, (d, which) -> {
                    Group nb = requireNotebook();
                    if (nb == null) return;
                    if (which == 0) showMembers(nb.id);
                    else if (which == 1) inviteNotebookMember(nb.id);
                    else Dialogs.confirm(this, getString(R.string.leave_notebook),
                            getString(R.string.leave_notebook_q, nb.name),
                            getString(R.string.leave_notebook), () -> {
                                engine.leaveGroup(nb.id);
                                selectNotebook(null);
                                switchTab(TAB_NOTES);
                            });
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private void inviteNotebookMember(String notebookId) {
        List<com.otutom.notes.data.Member> members = app.db.getActiveMembers(notebookId);
        List<Contact> candidates = new ArrayList<>();
        for (Contact c : app.db.getContacts()) {
            boolean present = false;
            for (com.otutom.notes.data.Member m : members) {
                if (m.peerId.equals(c.id)) present = true;
            }
            if (!present) candidates.add(c);
        }
        if (candidates.isEmpty()) {
            Dialogs.info(this, getString(R.string.invite_members),
                    getString(R.string.no_more_contacts));
            return;
        }
        String[] names = new String[candidates.size()];
        for (int i = 0; i < candidates.size(); i++) names[i] = candidates.get(i).name;
        new Dialogs.Builder(this)
                .setTitle(R.string.invite_members)
                .setItems(names, (d, which) -> {
                    engine.inviteToGroup(notebookId, candidates.get(which).id);
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    // ------------------------------------------------------------------ fronta

    private View buildQueue() {
        FrameLayout holder = new FrameLayout(this);
        queueList = new ListView(this);
        queueList.setBackgroundColor(Ui.BG);
        queueList.setDivider(null);
        queueList.setDividerHeight(0);
        queueList.setCacheColorHint(0);
        queueList.setClipToPadding(false);
        queueList.setPadding(0, Ui.dp(this, 6), 0, Ui.dp(this, 88));
        queueAdapter = new QueueAdapter();
        queueList.setAdapter(queueAdapter);

        LinearLayout empty = Ui.linear(this, LinearLayout.VERTICAL);
        empty.setGravity(Gravity.CENTER);
        empty.setPadding(Ui.dp(this, 32), Ui.dp(this, 32), Ui.dp(this, 32), Ui.dp(this, 32));
        TextView title = Ui.text(this, getString(R.string.queue_empty), 17, Ui.TEXT, true);
        title.setGravity(Gravity.CENTER);
        empty.addView(title);
        TextView hint = Ui.text(this, getString(R.string.queue_empty_hint), 13, Ui.TEXT2, false);
        hint.setGravity(Gravity.CENTER);
        hint.setPadding(0, Ui.dp(this, 8), 0, 0);
        empty.addView(hint);

        holder.addView(queueList, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        holder.addView(empty, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        queueList.setEmptyView(empty);
        queueList.setOnItemClickListener((parent, view, position, id) -> {
            com.otutom.notes.data.Message m = queueItems.get(position);
            if (m.group && m.groupId != null) openChat(m.groupId, true);
            else if (m.peerId != null) openChat(m.peerId, false);
        });
        loadQueue();
        return holder;
    }

    private void loadQueue() {
        queueItems.clear();
        queueItems.addAll(QueueRows.withTransfers(app, app.db.getOutgoingQueueAll(300), null));
        if (queueAdapter != null) queueAdapter.notifyDataSetChanged();
        lastQueueRevision = queueRevision();
    }

    private String queueRevision() {
        return app.db.queueRevision();
    }

    private String conversationLabel(com.otutom.notes.data.Message m) {
        if (m.group && m.groupId != null) {
            Group g = app.db.getGroup(m.groupId);
            return g == null ? getString(R.string.groups) : g.name;
        }
        Contact c = m.peerId == null ? null : app.db.getContact(m.peerId);
        return c == null ? (m.peerId == null ? "" : NetInfo.shortId(m.peerId)) : c.name;
    }

    private final class QueueAdapter extends BaseAdapter {
        @Override public int getCount() { return queueItems.size(); }
        @Override public Object getItem(int position) { return queueItems.get(position); }
        @Override public long getItemId(int position) { return position; }

        @Override
        public View getView(int position, View convertView, ViewGroup parent) {
            com.otutom.notes.data.Message m = queueItems.get(position);
            LinearLayout card = Ui.linear(MainActivity.this, LinearLayout.HORIZONTAL);
            card.setGravity(Gravity.CENTER_VERTICAL);
            card.setPadding(Ui.dp(MainActivity.this, 14), Ui.dp(MainActivity.this, 10),
                    Ui.dp(MainActivity.this, 4), Ui.dp(MainActivity.this, 10));
            card.setBackgroundColor(Ui.CARD);

            LinearLayout col = Ui.linear(MainActivity.this, LinearLayout.VERTICAL);
            LinearLayout head = Ui.linear(MainActivity.this, LinearLayout.HORIZONTAL);
            head.setGravity(Gravity.CENTER_VERTICAL);
            int stateColor = m.state == com.otutom.notes.core.Protocol.STATE_FAILED
                    ? Ui.DANGER
                    : m.state == com.otutom.notes.core.Protocol.STATE_QUEUED
                    ? Ui.WARN : Ui.GREEN_DARK;
            boolean sending = QueueRows.transferring(app, m);
            if (sending) stateColor = Ui.SENT;
            String state = sending ? getString(R.string.queue_transfer)
                    : m.state == com.otutom.notes.core.Protocol.STATE_FAILED
                    ? getString(R.string.queue_failed)
                    : m.state == com.otutom.notes.core.Protocol.STATE_QUEUED
                    ? getString(R.string.queue_waiting)
                    : getString(R.string.sent_state);
            head.addView(Ui.text(MainActivity.this, state, 12, stateColor, true));
            head.addView(Ui.text(MainActivity.this, " · " + conversationLabel(m), 12,
                    Ui.TEXT2, false));
            col.addView(head);

            String preview = com.otutom.notes.data.Db.preview(m);
            if (preview == null || preview.trim().isEmpty()) {
                preview = getString(R.string.attach_file);
            }
            TextView body = Ui.text(MainActivity.this, preview, 14, Ui.TEXT, false);
            body.setMaxLines(3);
            body.setEllipsize(TextUtils.TruncateAt.END);
            body.setPadding(0, Ui.dp(MainActivity.this, 3), 0, 0);
            col.addView(body);
            QueueRows.addDetails(MainActivity.this, app, col, m);
            TextView time = Ui.text(MainActivity.this, Ui.dateTime(m.timestamp), 11,
                    Ui.TEXT2, false);
            time.setPadding(0, Ui.dp(MainActivity.this, 2), 0, 0);
            col.addView(time);

            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            card.addView(col, clp);

            ImageView retry = Ui.iconButton(MainActivity.this, R.drawable.ic_send,
                    getString(R.string.queue_retry), Ui.GREEN_DARK, 40, v -> {
                        app.engine.retryMessage(m.id);
                        Ui.toast(MainActivity.this, getString(R.string.queue_retry_done));
                        loadQueue();
                    });
            card.addView(retry);
            ImageView trash = Ui.iconButton(MainActivity.this, R.drawable.ic_trash,
                    getString(R.string.delete), Ui.TEXT2, 40, v -> Dialogs.confirm(
                            MainActivity.this, getString(R.string.delete_message),
                            getString(R.string.queue_delete_q), getString(R.string.delete),
                            () -> {
                                app.engine.deleteMessageEverywhere(m);
                                loadQueue();
                            }));
            card.addView(trash);
            return card;
        }
    }

    // ------------------------------------------------------------------ nastavení

    private View buildSettings() {
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(Ui.BG);
        LinearLayout box = Ui.linear(this, LinearLayout.VERTICAL);
        box.setPadding(Ui.dp(this, 14), Ui.dp(this, 6), Ui.dp(this, 14), Ui.dp(this, 24));

        // Profil
        box.addView(Ui.section(this, getString(R.string.profile)));
        LinearLayout profile = Ui.card(this);
        TextView ptitle = Ui.text(this, getString(R.string.settings_name), 16, Ui.TEXT, true);
        profile.addView(ptitle);
        EditText name = Ui.singleLineInput(this, getString(R.string.settings_name_hint));
        name.setText(prefs.name());
        LinearLayout.LayoutParams nlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        nlp.topMargin = Ui.dp(this, 8);
        profile.addView(name, nlp);
        Button save = Ui.button(this, getString(R.string.save_name), true);
        LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        slp.topMargin = Ui.dp(this, 10);
        profile.addView(save, slp);
        save.setOnClickListener(v -> {
            String n = name.getText().toString().trim();
            if (n.isEmpty()) return;
            engine.renameSelf(n);
            Ui.toast(this, getString(R.string.name_saved));
            updateDrawerStatus();
        });
        box.addView(profile);

        // Vzhled – barevné téma a velikost písma pro celou aplikaci
        box.addView(Ui.section(this, getString(R.string.settings_appearance)));
        LinearLayout appearance = Ui.card(this);
        TextView fontHint = Ui.text(this, getString(R.string.settings_appearance_hint),
                12, Ui.TEXT2, false);
        fontHint.setLineSpacing(Ui.dp(this, 2), 1f);
        appearance.addView(fontHint);
        appearance.addView(Ui.divider(this, Ui.DIVIDER, 1));
        appearance.addView(valueRow(getString(R.string.settings_theme),
                themeLabel(), this::showThemeDialog));
        appearance.addView(Ui.divider(this, Ui.DIVIDER, 1));
        appearance.addView(valueRow(getString(R.string.settings_font_size),
                getString(R.string.font_size_value, prefs.fontPercent()), this::showFontDialog));
        box.addView(appearance);

        // Výchozí obrazovka
        box.addView(Ui.section(this, getString(R.string.settings_start_screen)));
        LinearLayout start = Ui.card(this);
        TextView startHint = Ui.text(this, getString(R.string.settings_start_hint),
                12, Ui.TEXT2, false);
        startHint.setLineSpacing(Ui.dp(this, 2), 1f);
        start.addView(startHint);
        start.addView(Ui.divider(this, Ui.DIVIDER, 1));
        start.addView(valueRow(getString(R.string.settings_start_screen),
                startScreenLabel(), this::showStartScreenDialog));
        box.addView(start);
        box.addView(Ui.section(this, getString(R.string.settings_my_id)));
        LinearLayout identity = Ui.card(this);
        IdentityStore.Identity id = IdentityStore.get(this);
        TextView idLabel = Ui.text(this, getString(R.string.identity_id), 12, Ui.TEXT2, false);
        identity.addView(idLabel);
        TextView idVal = Ui.text(this, id.id, 13, Ui.TEXT, false);
        idVal.setTypeface(Typeface.MONOSPACE);
        idVal.setTextIsSelectable(true);
        identity.addView(idVal);
        TextView fpLabel = Ui.text(this, getString(R.string.fingerprint), 12, Ui.TEXT2, false);
        LinearLayout.LayoutParams flp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        flp.topMargin = Ui.dp(this, 8);
        identity.addView(fpLabel, flp);
        TextView fp = Ui.text(this, id.fingerprint, 12, Ui.TEXT, false);
        fp.setTypeface(Typeface.MONOSPACE);
        fp.setTextIsSelectable(true);
        identity.addView(fp);
        LinearLayout idButtons = Ui.linear(this, LinearLayout.HORIZONTAL);
        idButtons.setPadding(0, Ui.dp(this, 10), 0, 0);
        Button qr = Ui.button(this, getString(R.string.show_qr), true);
        Button share = Ui.button(this, getString(R.string.share_invite), false);
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        blp.rightMargin = Ui.dp(this, 8);
        idButtons.addView(qr, blp);
        idButtons.addView(share, new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        identity.addView(idButtons);
        qr.setOnClickListener(v -> InviteDialogs.show(this, engine));
        share.setOnClickListener(v -> {
            try {
                InviteDialogs.share(this, engine.createInvite());
            } catch (Throwable t) {
                Ui.toast(this, t.getMessage());
            }
        });
        box.addView(identity);

        // Síť
        box.addView(Ui.section(this, getString(R.string.settings_network)));
        LinearLayout network = Ui.card(this);
        network.addView(settingSwitch(getString(R.string.settings_lan),
                getString(R.string.settings_lan_desc), prefs.lanEnabled(), value -> {
                    prefs.setLanEnabled(value);
                    engine.applySettings();
                }));
        network.addView(Ui.divider(this, Ui.DIVIDER, 1));
        network.addView(settingSwitch(getString(R.string.settings_bluetooth),
                getString(R.string.settings_bluetooth_desc), prefs.btEnabled(), value -> {
                    if (value && Build.VERSION.SDK_INT >= 31
                            && checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT)
                            != PackageManager.PERMISSION_GRANTED) {
                        requestPermissions(new String[]{Manifest.permission.BLUETOOTH_CONNECT}, 100);
                    }
                    prefs.setBtEnabled(value);
                    engine.applySettings();
                }));
        network.addView(Ui.divider(this, Ui.DIVIDER, 1));
        network.addView(settingSwitch(getString(R.string.settings_eco),
                getString(R.string.settings_eco_desc), prefs.eco(), value -> {
                    prefs.setEco(value);
                    engine.applySettings();
                }));
        network.addView(Ui.divider(this, Ui.DIVIDER, 1));
        network.addView(settingSwitch(getString(R.string.settings_service),
                getString(R.string.settings_service_desc), prefs.serviceEnabled(), value -> {
                    prefs.setServiceEnabled(value);
                    if (value) {
                        NetService.start(this);
                    } else {
                        NetService.stop(this);
                        handler.postDelayed(() -> {
                            if (prefs.onboarded()) engine.start();
                        }, 600);
                        Ui.toast(this, getString(R.string.service_stopped));
                    }
                }));
        // Adresy patří k zařízením (detail zařízení). Zde zůstávají jen staré
        // vlastní adresy, které se nepodařilo přiřadit – dokud je uživatel nesmaže.
        if (!prefs.customAddresses().isEmpty()) {
            network.addView(Ui.divider(this, Ui.DIVIDER, 1));
            network.addView(valueRow(getString(R.string.own_addresses_legacy),
                    customAddressesSummary(), this::showCustomAddresses));
        }
        box.addView(network);

        // Přílohy – zvlášť strop pro obrázky a zvlášť pro ostatní soubory
        box.addView(Ui.section(this, getString(R.string.settings_attachments)));
        LinearLayout attachments = Ui.card(this);
        TextView attHint = Ui.text(this, getString(R.string.settings_attachments_hint),
                12, Ui.TEXT2, false);
        attHint.setLineSpacing(Ui.dp(this, 2), 1f);
        attachments.addView(attHint);
        attachments.addView(Ui.divider(this, Ui.DIVIDER, 1));
        attachments.addView(valueRow(getString(R.string.settings_attachment_images),
                attachmentLimitLabel(prefs.imageLimit(), Prefs.DEFAULT_IMAGE_LIMIT),
                () -> showAttachmentLimitDialog(true)));
        attachments.addView(Ui.divider(this, Ui.DIVIDER, 1));
        attachments.addView(valueRow(getString(R.string.settings_attachment_files),
                attachmentLimitLabel(prefs.fileLimit(), Prefs.DEFAULT_FILE_LIMIT),
                () -> showAttachmentLimitDialog(false)));
        attachments.addView(Ui.divider(this, Ui.DIVIDER, 1));
        attachments.addView(valueRow(getString(R.string.settings_attachment_limit_reset),
                getString(R.string.settings_attachment_limit_reset_desc), () -> {
                    prefs.resetAttachmentLimits();
                    Ui.toast(this, getString(R.string.settings_attachment_limit_reset_done));
                    switchTab(TAB_SETTINGS);
                }));
        box.addView(attachments);

        // Poznámky – vzhled editoru
        box.addView(Ui.section(this, getString(R.string.settings_notes)));
        LinearLayout notesSection = Ui.card(this);
        TextView notesHint = Ui.text(this, getString(R.string.settings_notes_hint),
                12, Ui.TEXT2, false);
        notesHint.setLineSpacing(Ui.dp(this, 2), 1f);
        notesSection.addView(notesHint);
        notesSection.addView(Ui.divider(this, Ui.DIVIDER, 1));
        notesSection.addView(valueRow(getString(R.string.settings_note_font),
                getString(R.string.settings_note_sp, prefs.noteFontSp()),
                this::showNoteFontDialog));
        notesSection.addView(Ui.divider(this, Ui.DIVIDER, 1));
        notesSection.addView(valueRow(getString(R.string.settings_note_heading_step),
                getString(R.string.settings_note_sp, prefs.noteHeadingStep()),
                () -> showNoteSlider(getString(R.string.settings_note_heading_step),
                        prefs.noteHeadingStep(), 1, 16, true,
                        prefs::setNoteHeadingStep)));
        notesSection.addView(Ui.divider(this, Ui.DIVIDER, 1));
        notesSection.addView(valueRow(getString(R.string.settings_note_heading_space),
                getString(R.string.settings_note_px, prefs.noteHeadingSpace()),
                () -> showNoteSlider(getString(R.string.settings_note_heading_space),
                        prefs.noteHeadingSpace(), 0, 50, false,
                        prefs::setNoteHeadingSpace)));
        notesSection.addView(Ui.divider(this, Ui.DIVIDER, 1));
        notesSection.addView(valueRow(getString(R.string.settings_note_block_space),
                getString(R.string.settings_note_px, prefs.noteBlockSpace()),
                () -> showNoteSlider(getString(R.string.settings_note_block_space),
                        prefs.noteBlockSpace(), 0, 50, false,
                        prefs::setNoteBlockSpace)));
        box.addView(notesSection);

        box.addView(Ui.section(this, getString(R.string.settings_plugins)));
        box.addView(PluginSettings.card(this));

        // Úložiště a protokoly
        box.addView(Ui.section(this, getString(R.string.settings_security)));
        LinearLayout storage = Ui.card(this);
        long files = AttachmentStore.dirSize(AttachmentStore.attachmentsDir(this));
        long dbSize = getDatabasePath("vatra.db").length();
        String used = AttachmentStore.humanSize(files + dbSize);
        TextView st = Ui.text(this, getString(R.string.settings_storage_desc,
                used, app.db.countMessages()), 14, Ui.TEXT, false);
        storage.addView(st);
        TextView ft = Ui.text(this, getString(R.string.settings_storage_files,
                AttachmentStore.humanSize(files)), 12, Ui.TEXT2, false);
        storage.addView(ft);
        storage.addView(Ui.divider(this, Ui.DIVIDER, 1));
        // Diagnostika se zapíná/vypíná nad vlastními diagnostickými logy.
        storage.addView(settingSwitch(getString(R.string.settings_diagnostics),
                getString(R.string.settings_diagnostics_desc),
                prefs.diagnosticsEnabled(), value -> {
                    prefs.setDiagnosticsEnabled(value);
                    LogStore.onDiagnosticsChanged(value);
                    Ui.toast(this, getString(value
                            ? R.string.settings_diagnostics_on
                            : R.string.settings_diagnostics_off));
                }));
        storage.addView(Ui.divider(this, Ui.DIVIDER, 1));
        TextView logsTitle = Ui.text(this, getString(R.string.settings_logs), 14, Ui.TEXT, true);
        logsTitle.setPadding(0, Ui.dp(this, 10), 0, Ui.dp(this, 2));
        storage.addView(logsTitle);
        storage.addView(valueRow(getString(R.string.settings_log_dir),
                LogStore.locationLabel(this), () -> Dialogs.prompt(this,
                        getString(R.string.settings_log_dir),
                        getString(R.string.settings_log_dir_hint),
                        prefs.logDir(), false, false, text -> {
                            prefs.setLogDir(text);
                            LogStore.resetTarget();
                            LogStore.log("Settings", "log dir = " + prefs.logDir());
                            Ui.toast(this, getString(R.string.settings_log_dir_changed));
                            switchTab(TAB_SETTINGS);
                        })));
        storage.addView(Ui.divider(this, Ui.DIVIDER, 1));
        storage.addView(valueRow(getString(R.string.share_logs),
                getString(R.string.settings_logs_share_desc), () -> LogStore.share(this)));
        storage.addView(Ui.divider(this, Ui.DIVIDER, 1));
        storage.addView(valueRow(getString(R.string.battery_optimization),
                getString(R.string.battery_optimization_desc), this::openBattery));
        storage.addView(Ui.divider(this, Ui.DIVIDER, 1));
        storage.addView(valueRow(getString(R.string.settings_delete_all),
                getString(R.string.settings_delete_all_desc), this::confirmDeleteAll));
        box.addView(storage);

        // Aktualizace – vlastní APK kontaktům nebo sdílení souboru
        box.addView(Ui.section(this, getString(R.string.settings_updates)));
        LinearLayout updates = Ui.card(this);
        TextView current = Ui.text(this, getString(R.string.settings_update_current,
                App.versionLabel(this)), 14, Ui.TEXT, true);
        updates.addView(current);
        TextView upHint = Ui.text(this, getString(R.string.settings_update_hint),
                12, Ui.TEXT2, false);
        upHint.setLineSpacing(Ui.dp(this, 2), 1f);
        upHint.setPadding(0, Ui.dp(this, 6), 0, Ui.dp(this, 4));
        updates.addView(upHint);
        updates.addView(Ui.divider(this, Ui.DIVIDER, 1));
        updates.addView(valueRow(getString(R.string.settings_update_install_here),
                getString(R.string.settings_update_install_here_desc), this::installSelfApk));
        updates.addView(Ui.divider(this, Ui.DIVIDER, 1));
        updates.addView(valueRow(getString(R.string.settings_update_send_all),
                getString(R.string.settings_update_send_all_desc),
                this::sendUpdatesToAll));
        updates.addView(Ui.divider(this, Ui.DIVIDER, 1));
        updates.addView(valueRow(getString(R.string.settings_update_send_selected),
                getString(R.string.settings_update_pick_hint),
                this::sendUpdatesToSelected));
        updates.addView(Ui.divider(this, Ui.DIVIDER, 1));
        updates.addView(valueRow(getString(R.string.settings_update_share),
                getString(R.string.settings_update_share_desc), this::shareSelfApk));
        box.addView(updates);

        // O aplikaci
        box.addView(Ui.section(this, getString(R.string.settings_about)));
        LinearLayout about = Ui.card(this);
        about.addView(valueRow(getString(R.string.about_title),
                App.versionLabel(this) + " · " + getString(R.string.about_license),
                () -> Dialogs.scrollInfo(this, getString(R.string.about_title),
                        getString(R.string.about_text, App.versionLabel(this)))));
        TextView note = Ui.text(this, getString(R.string.no_internet_note), 12, Ui.TEXT2, false);
        note.setPadding(0, Ui.dp(this, 10), 0, 0);
        note.setLineSpacing(Ui.dp(this, 2), 1f);
        about.addView(note);
        box.addView(about);

        scroll.addView(box);
        return scroll;
    }

    private String startScreenLabel() {
        int v = prefs.startScreen();
        if (v == 1) return getString(R.string.start_groups);
        if (v == 2) return getString(R.string.start_last) + " – "
                + (prefs.lastTab() == 1 ? getString(R.string.start_groups)
                : getString(R.string.start_contacts));
        return getString(R.string.start_contacts);
    }

    private String themeLabel() {
        String t = prefs.theme();
        if (Prefs.THEME_LIGHT.equals(t)) return getString(R.string.theme_light);
        if (Prefs.THEME_DARK.equals(t)) return getString(R.string.theme_dark);
        return getString(R.string.theme_system);
    }

    /** Světlý / tmavý / podle systému; po volbě se obrazovka ihned překreslí. */
    private void showThemeDialog() {
        final String[] values = {Prefs.THEME_LIGHT, Prefs.THEME_DARK, Prefs.THEME_SYSTEM};
        String[] items = {getString(R.string.theme_light), getString(R.string.theme_dark),
                getString(R.string.theme_system)};
        String current = prefs.theme();
        int selected = Prefs.THEME_LIGHT.equals(current) ? 0
                : Prefs.THEME_DARK.equals(current) ? 1 : 2;
        new Dialogs.Builder(this)
                .setTitle(R.string.settings_theme)
                .setSingleChoiceItems(items, selected, (d, which) -> {
                    d.dismiss();
                    prefs.setTheme(values[which]);
                    Ui.applyTheme(Prefs.dark(this));
                    pendingTab = tab;
                    recreate();
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    /** Volba velikosti písma 80–200 % po deseti procentech. */
    private void showFontDialog() {
        final int[] values = new int[13];
        String[] items = new String[values.length];
        int selected = 0;
        for (int i = 0; i < values.length; i++) {
            values[i] = 80 + i * 10;
            items[i] = getString(R.string.font_size_value, values[i]);
            if (values[i] == prefs.fontPercent()) selected = i;
        }
        new Dialogs.Builder(this)
                .setTitle(R.string.settings_font_size)
                .setSingleChoiceItems(items, selected, (d, which) -> {
                    d.dismiss();
                    prefs.setFontPercent(values[which]);
                    Ui.toast(this, getString(R.string.settings_font_changed));
                    pendingTab = tab;
                    recreate();
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private void showStartScreenDialog() {
        String[] items = {getString(R.string.start_contacts), getString(R.string.start_groups),
                getString(R.string.start_last)};
        new Dialogs.Builder(this)
                .setTitle(R.string.settings_start_screen)
                .setSingleChoiceItems(items, prefs.startScreen(), (d, which) -> {
                    prefs.setStartScreen(which);
                    d.dismiss();
                    switchTab(TAB_SETTINGS);
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private void showNoteFontDialog() {
        final int[] values = {12, 14, 16, 18, 20, 22, 24, 26, 28};
        String[] items = new String[values.length];
        int selected = 0;
        for (int i = 0; i < values.length; i++) {
            items[i] = getString(R.string.settings_note_sp, values[i]);
            if (values[i] == prefs.noteFontSp()) selected = i;
        }
        new Dialogs.Builder(this)
                .setTitle(R.string.settings_note_font)
                .setSingleChoiceItems(items, selected, (d, which) -> {
                    prefs.setNoteFontSp(values[which]);
                    d.dismiss();
                    switchTab(TAB_SETTINGS);
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private interface IntSetter {
        void set(int value);
    }

    /** Posuvník 0–50 px (nebo 1–16 sp u kroku nadpisů). */
    private void showNoteSlider(String title, int current, int min, int max,
                                boolean sp, IntSetter setter) {
        LinearLayout box = Ui.linear(this, LinearLayout.VERTICAL);
        int pad = Ui.dp(this, 24);
        box.setPadding(pad, Ui.dp(this, 8), pad, 0);
        TextView value = Ui.text(this, sp
                ? getString(R.string.settings_note_sp, current)
                : getString(R.string.settings_note_px, current), 16, Ui.TEXT, true);
        box.addView(value);
        android.widget.SeekBar seek = new android.widget.SeekBar(this);
        seek.setMax(max - min);
        seek.setProgress(Math.max(0, Math.min(max - min, current - min)));
        seek.setOnSeekBarChangeListener(new android.widget.SeekBar.OnSeekBarChangeListener() {
            @Override public void onProgressChanged(android.widget.SeekBar sb, int progress,
                                                    boolean fromUser) {
                int v = min + progress;
                value.setText(sp ? getString(R.string.settings_note_sp, v)
                        : getString(R.string.settings_note_px, v));
            }
            @Override public void onStartTrackingTouch(android.widget.SeekBar sb) {}
            @Override public void onStopTrackingTouch(android.widget.SeekBar sb) {}
        });
        LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        slp.topMargin = Ui.dp(this, 6);
        box.addView(seek, slp);
        int[] result = {current};
        seek.setOnSeekBarChangeListener(new android.widget.SeekBar.OnSeekBarChangeListener() {
            @Override public void onProgressChanged(android.widget.SeekBar sb, int progress,
                                                    boolean fromUser) {
                result[0] = min + progress;
                value.setText(sp ? getString(R.string.settings_note_sp, result[0])
                        : getString(R.string.settings_note_px, result[0]));
            }
            @Override public void onStartTrackingTouch(android.widget.SeekBar sb) {}
            @Override public void onStopTrackingTouch(android.widget.SeekBar sb) {}
        });
        new Dialogs.Builder(this)
                .setTitle(title)
                .setView(box)
                .setPositiveButton(R.string.save, (d, w) -> {
                    setter.set(result[0]);
                    switchTab(TAB_SETTINGS);
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private String contactVersionLabel(Contact c) {
        String v = app.db.getContactAppVersion(c.id);
        return v == null || v.trim().isEmpty()
                ? getString(R.string.settings_update_unknown) : v;
    }

    private List<Contact> outdatedContacts() {
        List<Contact> out = new ArrayList<>();
        String current = App.versionName(this);
        for (Contact c : app.db.getContacts()) {
            if (App.versionOlder(app.db.getContactAppVersion(c.id), current)) out.add(c);
        }
        return out;
    }

    private void sendUpdatesToAll() {
        final List<Contact> targets = outdatedContacts();
        if (targets.isEmpty()) {
            Ui.toast(this, getString(R.string.settings_update_none));
            return;
        }
        Dialogs.confirm(this, getString(R.string.settings_update_send_all),
                getString(R.string.settings_update_confirm, targets.size()),
                getString(R.string.settings_update_send_all), () -> sendApk(targets));
    }

    private void sendUpdatesToSelected() {
        final List<Contact> contacts = app.db.getContacts();
        if (contacts.isEmpty()) {
            Ui.toast(this, getString(R.string.notes_no_notebook));
            return;
        }
        String[] items = new String[contacts.size()];
        final boolean[] checked = new boolean[contacts.size()];
        for (int i = 0; i < contacts.size(); i++) {
            Contact c = contacts.get(i);
            items[i] = getString(R.string.settings_update_contact, c.name,
                    contactVersionLabel(c));
        }
        new Dialogs.Builder(this)
                .setTitle(R.string.settings_update_send_selected)
                .setMultiChoiceItems(items, checked,
                        (d, which, isChecked) -> checked[which] = isChecked)
                .setPositiveButton(R.string.send, (d, w) -> {
                    List<Contact> targets = new ArrayList<>();
                    for (int i = 0; i < contacts.size(); i++) {
                        if (checked[i]) targets.add(contacts.get(i));
                    }
                    if (targets.isEmpty()) {
                        Ui.toast(this, getString(R.string.settings_update_no_selection));
                        return;
                    }
                    sendApk(targets);
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private void sendApk(List<Contact> targets) {
        try {
            List<String> ids = new ArrayList<>();
            for (Contact c : targets) ids.add(c.id);
            int sent = engine.sendSelfApk(ids);
            Ui.toast(this, getString(R.string.settings_update_sent, sent));
        } catch (Throwable t) {
            Ui.toast(this, getString(R.string.error) + ": " + t.getMessage());
        }
    }

    /** Zkopíruje běžící APK do cache, odkud ho může číst instalátor i sdílení. */
    private java.io.File copySelfApkToShare() throws java.io.IOException {
        File src = new File(getApplicationInfo().sourceDir);
        File dir = com.otutom.notes.media.AttachmentProvider.apkShareDir(this);
        File dst = new File(dir, "NotesOtuTom-" + App.versionName(this) + ".apk");
        try (java.io.FileInputStream in = new java.io.FileInputStream(src);
             java.io.FileOutputStream out = new java.io.FileOutputStream(dst)) {
            byte[] buf = new byte[64 * 1024];
            int n;
            while ((n = in.read(buf)) > 0) out.write(buf, 0, n);
        }
        return dst;
    }

    /** Otevře systémový instalátor s vlastním APK – instalace nebo přeinstalace. */
    private void installSelfApk() {
        try {
            copySelfApkToShare();
            android.net.Uri uri = com.otutom.notes.media.AttachmentProvider.apkUri(this);
            Intent install = new Intent(Intent.ACTION_VIEW);
            install.setDataAndType(uri, "application/vnd.android.package-archive");
            install.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            startActivity(install);
        } catch (Throwable t) {
            Ui.toast(this, getString(R.string.error) + ": " + t.getMessage());
        }
    }

    private void shareSelfApk() {
        try {
            copySelfApkToShare();
            android.net.Uri uri = com.otutom.notes.media.AttachmentProvider.apkUri(this);
            Intent send = new Intent(Intent.ACTION_SEND);
            send.setType("application/vnd.android.package-archive");
            send.putExtra(Intent.EXTRA_STREAM, uri);
            send.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            startActivity(Intent.createChooser(send, getString(R.string.settings_update_share)));
        } catch (Throwable t) {
            Ui.toast(this, getString(R.string.error) + ": " + t.getMessage());
        }
    }

    private LinearLayout settingSwitch(String title, String desc, boolean checked, SwitchCallback cb) {
        LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(0, Ui.dp(this, 8), 0, Ui.dp(this, 8));
        LinearLayout col = Ui.linear(this, LinearLayout.VERTICAL);
        col.addView(Ui.text(this, title, 15, Ui.TEXT, true));
        if (desc != null && !desc.isEmpty()) {
            TextView d = Ui.text(this, desc, 12, Ui.TEXT2, false);
            d.setLineSpacing(Ui.dp(this, 2), 1f);
            col.addView(d);
        }
        row.addView(col, new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        Switch sw = new Switch(this);
        sw.setChecked(checked);
        sw.setShowText(false);
        sw.setPadding(Ui.dp(this, 8), 0, 0, 0);
        sw.setOnCheckedChangeListener((buttonView, isChecked) -> cb.onChanged(isChecked));
        row.addView(sw);
        row.setOnClickListener(v -> sw.setChecked(!sw.isChecked()));
        row.setBackground(Ui.selectableRow(this));
        return row;
    }

    private String customAddressesSummary() {
        List<String> addresses = prefs.customAddresses();
        if (addresses.isEmpty()) return getString(R.string.unavailable);
        String count = addresses.size() == 1
                ? getString(R.string.custom_addresses_one)
                : getString(R.string.custom_addresses_count, addresses.size());
        return count + " · " + addresses.get(0) + (addresses.size() > 1 ? " …" : "");
    }

    /** Seznam vlastních adres; první se při spojení zkouší jako první. */
    private void showCustomAddresses() {
        LinearLayout content = Ui.linear(this, LinearLayout.VERTICAL);
        int pad = Ui.dp(this, 24);
        content.setPadding(pad, Ui.dp(this, 8), pad, 0);

        TextView hint = Ui.text(this, getString(R.string.custom_addresses_priority),
                13, Ui.TEXT2, false);
        hint.setLineSpacing(Ui.dp(this, 2), 1f);
        content.addView(hint);

        ScrollView scroll = new ScrollView(this);
        LinearLayout list = Ui.linear(this, LinearLayout.VERTICAL);
        list.setPadding(0, Ui.dp(this, 8), 0, Ui.dp(this, 4));
        scroll.addView(list);
        int maxHeight = Math.min(Ui.dp(this, 340),
                (int) (getResources().getDisplayMetrics().heightPixels * 0.48f));
        content.addView(scroll, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, maxHeight));

        Button add = Ui.button(this, getString(R.string.custom_addresses_add), true);
        LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        alp.topMargin = Ui.dp(this, 10);
        content.addView(add, alp);

        Dialogs.Box dialog = new Dialogs.Builder(this)
                .setTitle(R.string.custom_addresses_title)
                .setView(content)
                .setPositiveButton(R.string.close, null)
                .create();

        final Runnable[] render = new Runnable[1];
        render[0] = () -> {
            list.removeAllViews();
            List<String> addresses = prefs.customAddresses();
            if (addresses.isEmpty()) {
                TextView empty = Ui.text(this, getString(R.string.custom_addresses_none),
                        14, Ui.TEXT2, false);
                empty.setPadding(0, Ui.dp(this, 12), 0, Ui.dp(this, 12));
                list.addView(empty);
                return;
            }
            for (int i = 0; i < addresses.size(); i++) {
                final String address = addresses.get(i);
                LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
                row.setGravity(Gravity.CENTER_VERTICAL);
                row.setPadding(0, Ui.dp(this, 7), 0, Ui.dp(this, 7));
                TextView priority = Ui.text(this, String.valueOf(i + 1), 13,
                        Ui.GREEN_DARK, true);
                priority.setGravity(Gravity.CENTER);
                priority.setBackground(Ui.round(Ui.GREEN_LIGHT, Ui.dp(this, 16)));
                row.addView(priority, new LinearLayout.LayoutParams(
                        Ui.dp(this, 26), Ui.dp(this, 26)));
                TextView value = Ui.text(this, address, 16, Ui.TEXT, false);
                value.setSingleLine(true);
                value.setEllipsize(TextUtils.TruncateAt.MIDDLE);
                LinearLayout.LayoutParams vlp = new LinearLayout.LayoutParams(0,
                        ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                vlp.leftMargin = Ui.dp(this, 10);
                row.addView(value, vlp);
                row.addView(Ui.iconButton(this, R.drawable.ic_trash,
                        getString(R.string.delete), Ui.DANGER, 38, v -> {
                            prefs.removeCustomAddress(address);
                            engine.applySettings();
                            Ui.toast(this, getString(R.string.custom_addresses_removed));
                            render[0].run();
                        }));
                list.addView(row);
            }
        };
        render[0].run();

        add.setOnClickListener(v -> {
            dialog.dismiss();
            Dialogs.prompt(this, getString(R.string.custom_addresses_add),
                    getString(R.string.custom_addresses_hint), "", false, false, text -> {
                        String value = text == null ? "" : text.trim();
                        if (value.isEmpty()) return;
                        if (NetInfo.parseHostPort(value, NetInfo.DEFAULT_PORT) == null) {
                            Ui.toast(this, getString(R.string.custom_addresses_invalid));
                            return;
                        }
                        if (!prefs.addCustomAddress(value)) {
                            Ui.toast(this, getString(R.string.custom_addresses_exists));
                            return;
                        }
                        engine.applySettings();
                        Ui.toast(this, getString(R.string.custom_addresses_added));
                        showCustomAddresses();
                    });
        });
        dialog.show();
    }

    private String attachmentLimitLabel(int bytes, int defaultBytes) {
        String label = Prefs.formatAttachmentLimit(bytes);
        if (bytes == defaultBytes) {
            label += " · " + getString(R.string.settings_attachment_limit_default);
        }
        return label;
    }

    private void showAttachmentLimitDialog(boolean image) {
        String title = getString(image
                ? R.string.settings_attachment_images
                : R.string.settings_attachment_files);
        int current = image ? prefs.imageLimit() : prefs.fileLimit();
        Dialogs.prompt(this, title, getString(R.string.settings_attachment_limit_hint),
                Prefs.formatAttachmentLimit(current), false, false, text -> {
                    long parsed = Prefs.parseAttachmentLimit(text);
                    if (parsed < Prefs.MIN_ATTACHMENT_LIMIT
                            || parsed > Prefs.MAX_ATTACHMENT_LIMIT) {
                        Ui.toast(this, getString(R.string.settings_attachment_limit_invalid));
                        return;
                    }
                    if (image) prefs.setImageLimit((int) parsed);
                    else prefs.setFileLimit((int) parsed);
                    Ui.toast(this, getString(R.string.settings_attachment_limit_saved));
                    switchTab(TAB_SETTINGS);
                });
    }

    LinearLayout valueRow(String title, String value, Runnable click) {
        LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(0, Ui.dp(this, 10), 0, Ui.dp(this, 10));
        row.setBackground(Ui.selectableRow(this));
        LinearLayout col = Ui.linear(this, LinearLayout.VERTICAL);
        col.addView(Ui.text(this, title, 15, Ui.TEXT, false));
        if (value != null && !value.isEmpty()) {
            col.addView(Ui.text(this, value, 12, Ui.TEXT2, false));
        }
        row.addView(col, new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        ImageView chevron = new ImageView(this);
        chevron.setImageResource(R.drawable.ic_chevron);
        chevron.setColorFilter(Ui.TEXT2);
        row.addView(chevron, new LinearLayout.LayoutParams(Ui.dp(this, 20), Ui.dp(this, 20)));
        row.setOnClickListener(v -> {
            if (click != null) click.run();
        });
        return row;
    }

    private void openBattery() {
        try {
            startActivity(new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS));
        } catch (Throwable t) {
            Dialogs.info(this, getString(R.string.battery_optimization),
                    getString(R.string.battery_optimization_desc));
        }
    }

    private void confirmDeleteAll() {
        Dialogs.confirm(this, getString(R.string.settings_delete_all),
                getString(R.string.settings_delete_all_q),
                getString(R.string.settings_delete_confirm), () -> {
                    try {
                        NetService.stop(this);
                        engine.stop();
                        app.db.clearAll();
                        deleteTree(AttachmentStore.attachmentsDir(this));
                        deleteTree(new File(getFilesDir(), "doplnky"));
                        prefs.reset();
                        IdentityStore.resetCache();
                        recreate();
                    } catch (Throwable t) {
                        Ui.toast(this, getString(R.string.error) + ": " + t.getMessage());
                    }
                });
    }

    private void deleteTree(File f) {
        if (f == null || !f.exists()) return;
        if (f.isDirectory()) {
            File[] files = f.listFiles();
            if (files != null) for (File x : files) deleteTree(x);
        }
        f.delete();
    }

    // ------------------------------------------------------------------ prázdný stav

    private View emptyState(int icon, String title, String hint, String button, Runnable action) {
        LinearLayout box = Ui.linear(this, LinearLayout.VERTICAL);
        box.setGravity(Gravity.CENTER);
        box.setPadding(Ui.dp(this, 28), Ui.dp(this, 20), Ui.dp(this, 28), Ui.dp(this, 60));
        ImageView img = new ImageView(this);
        img.setImageResource(icon);
        img.setColorFilter(Ui.TEXT2);
        img.setAlpha(0.6f);
        LinearLayout.LayoutParams ilp = new LinearLayout.LayoutParams(Ui.dp(this, 72), Ui.dp(this, 72));
        ilp.bottomMargin = Ui.dp(this, 12);
        box.addView(img, ilp);
        TextView t = Ui.text(this, title, 18, Ui.TEXT, true);
        t.setGravity(Gravity.CENTER);
        box.addView(t);
        TextView h = Ui.text(this, hint, 13, Ui.TEXT2, false);
        h.setGravity(Gravity.CENTER);
        h.setLineSpacing(Ui.dp(this, 2), 1f);
        LinearLayout.LayoutParams hlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        hlp.topMargin = Ui.dp(this, 6);
        box.addView(h, hlp);
        if (button != null) {
            Button b = Ui.button(this, button, true);
            LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            blp.topMargin = Ui.dp(this, 18);
            box.addView(b, blp);
            b.setOnClickListener(v -> action.run());
        }
        return box;
    }

    // ------------------------------------------------------------------ adaptéry

    private final class ContactAdapter extends BaseAdapter {
        @Override public int getCount() { return contacts.size(); }
        @Override public Object getItem(int position) { return contacts.get(position); }
        @Override public long getItemId(int position) { return position; }

        @Override
        public View getView(int position, View convertView, ViewGroup parent) {
            Contact c = contacts.get(position);
            LinearLayout row = Ui.linear(MainActivity.this, LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setBackgroundColor(Ui.CARD);
            row.setBackground(Ui.selectableRow(MainActivity.this));
            row.setPadding(Ui.dp(MainActivity.this, 14), Ui.dp(MainActivity.this, 11),
                    Ui.dp(MainActivity.this, 14), Ui.dp(MainActivity.this, 11));

            FrameLayout av = new FrameLayout(MainActivity.this);
            av.addView(Ui.avatar(MainActivity.this, c.name, 48),
                    new FrameLayout.LayoutParams(Ui.dp(MainActivity.this, 48), Ui.dp(MainActivity.this, 48)));
            row.addView(av);

            LinearLayout col = Ui.linear(MainActivity.this, LinearLayout.VERTICAL);
            TextView n = Ui.text(MainActivity.this, c.name, 16, Ui.TEXT, true);
            n.setSingleLine(true);
            n.setEllipsize(TextUtils.TruncateAt.END);
            col.addView(n);
            // Semafor spojení místo náhledu zprávy: IP (LAN/Tailscale) a BT.
            LinearLayout pills = Ui.linear(MainActivity.this, LinearLayout.HORIZONTAL);
            if (c.removed()) {
                // Druhé zařízení mě odebralo: červeně, žádný stav spojení.
                TextView r = Ui.statusPill(MainActivity.this, getString(R.string.device_removed_pill), true);
                r.setBackground(Ui.round(Ui.DANGER, Ui.dp(MainActivity.this, 10)));
                pills.addView(r);
            } else {
                String ip = engine.ipTransport(c.id);
                pills.addView(Ui.statusPill(MainActivity.this, ip == null ? "IP" : ip, ip != null));
                pills.addView(Ui.statusPill(MainActivity.this, "BT", engine.hasBleConnection(c.id)));
            }
            LinearLayout.LayoutParams plp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            plp.topMargin = Ui.dp(MainActivity.this, 5);
            col.addView(pills, plp);
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            clp.leftMargin = Ui.dp(MainActivity.this, 12);
            clp.rightMargin = Ui.dp(MainActivity.this, 8);
            row.addView(col, clp);

            LinearLayout right = Ui.linear(MainActivity.this, LinearLayout.VERTICAL);
            right.setGravity(Gravity.END);
            TextView time = Ui.text(MainActivity.this, Ui.listTime(c.lastMessageTime), 11, Ui.TEXT2, false);
            right.addView(time);
            if (c.unread > 0) {
                TextView badge = Ui.badge(MainActivity.this, c.unread);
                LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                        Ui.dp(MainActivity.this, 20), Ui.dp(MainActivity.this, 20));
                blp.topMargin = Ui.dp(MainActivity.this, 6);
                blp.gravity = Gravity.END;
                right.addView(badge, blp);
            }
            row.addView(right);
            return row;
        }
    }

    private final class GroupAdapter extends BaseAdapter {
        @Override public int getCount() { return groups.size(); }
        @Override public Object getItem(int position) { return groups.get(position); }
        @Override public long getItemId(int position) { return position; }

        @Override
        public View getView(int position, View convertView, ViewGroup parent) {
            Group g = groups.get(position);
            LinearLayout row = Ui.linear(MainActivity.this, LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setBackground(Ui.selectableRow(MainActivity.this));
            row.setPadding(Ui.dp(MainActivity.this, 14), Ui.dp(MainActivity.this, 16),
                    Ui.dp(MainActivity.this, 14), Ui.dp(MainActivity.this, 16));
            row.addView(Ui.avatar(MainActivity.this, g.name, 48));
            LinearLayout col = Ui.linear(MainActivity.this, LinearLayout.VERTICAL);
            TextView n = Ui.text(MainActivity.this, g.name, 16, Ui.TEXT, true);
            n.setSingleLine(true);
            n.setEllipsize(TextUtils.TruncateAt.END);
            col.addView(n);
            String preview = g.lastMessage == null || g.lastMessage.isEmpty()
                    ? getString(R.string.no_messages) : g.lastMessage;
            TextView p = Ui.text(MainActivity.this, preview, 13, Ui.TEXT2, false);
            p.setSingleLine(true);
            p.setEllipsize(TextUtils.TruncateAt.END);
            col.addView(p);
            TextView members = Ui.text(MainActivity.this,
                    getString(R.string.group_members_count, g.memberCount), 11, Ui.TEXT2, false);
            col.addView(members);
            int invited = 0;
            for (com.otutom.notes.data.Member m : app.db.getActiveMembers(g.id)) {
                if (m.status == com.otutom.notes.core.Protocol.MEMBER_INVITED) invited++;
            }
            if (invited > 0) {
                col.addView(Ui.text(MainActivity.this,
                        getString(R.string.group_invited_count, invited), 11,
                        Ui.WARN, true));
            }
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            clp.leftMargin = Ui.dp(MainActivity.this, 12);
            clp.rightMargin = Ui.dp(MainActivity.this, 8);
            row.addView(col, clp);
            LinearLayout right = Ui.linear(MainActivity.this, LinearLayout.VERTICAL);
            right.setGravity(Gravity.END);
            right.addView(Ui.text(MainActivity.this, Ui.listTime(g.lastMessageTime), 11, Ui.TEXT2, false));
            if (g.unread > 0) {
                LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                        Ui.dp(MainActivity.this, 20), Ui.dp(MainActivity.this, 20));
                blp.topMargin = Ui.dp(MainActivity.this, 6);
                blp.gravity = Gravity.END;
                right.addView(Ui.badge(MainActivity.this, g.unread), blp);
            }
            row.addView(right);
            return row;
        }
    }

    private interface SwitchCallback {
        void onChanged(boolean value);
    }

    // ------------------------------------------------------------------ drawer

    private void buildDrawer() {
        drawerOverlay = new FrameLayout(this);
        drawerOverlay.setVisibility(View.GONE);
        View scrim = new View(this);
        scrim.setBackgroundColor(0x99000000);
        scrim.setOnClickListener(v -> closeDrawer());
        drawerScrim = scrim;
        drawerOverlay.addView(scrim, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        int width = Math.min(Ui.dp(this, 300),
                (int) (getResources().getDisplayMetrics().widthPixels * 0.84f));
        drawerWidth = width;
        drawerPanel = Ui.linear(this, LinearLayout.VERTICAL);
        drawerPanel.setBackgroundColor(Ui.NAVY);
        FrameLayout.LayoutParams plp = new FrameLayout.LayoutParams(width,
                ViewGroup.LayoutParams.MATCH_PARENT);
        plp.gravity = Gravity.START;
        drawerOverlay.addView(drawerPanel, plp);

        LinearLayout header = Ui.linear(this, LinearLayout.HORIZONTAL);
        header.setGravity(Gravity.CENTER_VERTICAL);
        header.setPadding(Ui.dp(this, 20), Ui.dp(this, 30), Ui.dp(this, 16), Ui.dp(this, 22));
        IdentityStore.Identity id = IdentityStore.get(this);
        header.addView(Ui.avatar(this, prefs.name(), 56));
        LinearLayout hcol = Ui.linear(this, LinearLayout.VERTICAL);
        drawerName = Ui.text(this, prefs.name(), 18, Ui.WHITE, true);
        drawerName.setSingleLine(true);
        drawerName.setEllipsize(TextUtils.TruncateAt.END);
        drawerStatus = Ui.text(this, "ID " + NetInfo.shortId(id.id), 12, 0xFFB8C4CF, false);
        drawerStatus.setSingleLine(true);
        hcol.addView(drawerName);
        hcol.addView(drawerStatus);
        LinearLayout.LayoutParams hlp = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        hlp.leftMargin = Ui.dp(this, 12);
        header.addView(hcol, hlp);
        drawerPanel.addView(header);
        drawerPanel.addView(Ui.divider(this, 0xFF33475C, 1));

        drawerPanel.addView(drawerItem(R.drawable.ic_contacts, getString(R.string.nav_contacts), TAB_DEVICES));
        drawerPanel.addView(drawerItem(R.drawable.ic_groups, getString(R.string.nav_groups), TAB_GROUPS));
        drawerPanel.addView(drawerItem(R.drawable.ic_notes, getString(R.string.nav_notes), TAB_NOTES));
        drawerPanel.addView(drawerItem(R.drawable.ic_list_check, getString(R.string.nav_tasks), TAB_TASKS));
        drawerPanel.addView(drawerItem(R.drawable.ic_cast, getString(R.string.nav_cast), TAB_CAST));
        pluginSections = Ui.linear(this, LinearLayout.VERTICAL);
        drawerPanel.addView(pluginSections);
        updatePluginSections();
        View spacer = new View(this);
        drawerPanel.addView(spacer, new LinearLayout.LayoutParams(1, 0, 1f));
        // Fronta a Nastavení dole, těsně nad semaforem LAN/BT.
        drawerPanel.addView(Ui.divider(this, 0xFF33475C, 1));
        drawerPanel.addView(drawerItem(R.drawable.ic_queue, getString(R.string.nav_queue), TAB_QUEUE));
        drawerPanel.addView(drawerItem(R.drawable.ic_settings, getString(R.string.nav_settings), TAB_SETTINGS));
        updateDrawerSelection();

        // Semafor spojení: dvě jednobarevné ikony. Neaktivní šedá,
        // navázané spojení zelená. LAN je primární, BLE běží trvale.
        LinearLayout status = Ui.linear(this, LinearLayout.HORIZONTAL);
        status.setGravity(Gravity.CENTER_VERTICAL);
        status.setPadding(Ui.dp(this, 20), Ui.dp(this, 12), Ui.dp(this, 20), Ui.dp(this, 4));
        lanIcon = new ImageView(this);
        lanIcon.setImageResource(R.drawable.ic_wifi);
        lanIcon.setContentDescription(getString(R.string.net_lan));
        status.addView(lanIcon, new LinearLayout.LayoutParams(Ui.dp(this, 22), Ui.dp(this, 22)));
        TextView lanLabel = Ui.text(this, getString(R.string.net_lan), 13, 0xFFB8C4CF, false);
        LinearLayout.LayoutParams llp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        llp.leftMargin = Ui.dp(this, 7);
        status.addView(lanLabel, llp);
        btIcon = new ImageView(this);
        btIcon.setImageResource(R.drawable.ic_bluetooth);
        btIcon.setContentDescription(getString(R.string.net_ble));
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                Ui.dp(this, 22), Ui.dp(this, 22));
        blp.leftMargin = Ui.dp(this, 26);
        status.addView(btIcon, blp);
        TextView btLabel = Ui.text(this, getString(R.string.net_ble), 13, 0xFFB8C4CF, false);
        LinearLayout.LayoutParams btlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        btlp.leftMargin = Ui.dp(this, 7);
        status.addView(btLabel, btlp);
        drawerPanel.addView(status);

        TextView footer = Ui.text(this, App.versionLabel(this) + "\nGPLv3",
                11, 0xFF8FA3B5, false);
        footer.setPadding(Ui.dp(this, 20), Ui.dp(this, 4), Ui.dp(this, 20), Ui.dp(this, 24));
        footer.setLineSpacing(Ui.dp(this, 2), 1f);
        drawerPanel.addView(footer);

        root.addView(drawerOverlay, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        // Systémové gesto Zpět bere tažení od levého okraje. Pás uprostřed
        // výšky (Android dovolí nejvýš 200 dp) necháme aplikaci, aby šlo
        // menu vytáhnout i přímo od kraje.
        if (Build.VERSION.SDK_INT >= 29) {
            root.addOnLayoutChangeListener((v, l, t, r, b, ol, ot, or, ob) -> {
                int h = b - t;
                int band = Math.min(Ui.dp(this, 200), h);
                int top = Math.max(0, (h - band) / 2);
                v.setSystemGestureExclusionRects(Collections.singletonList(
                        new Rect(0, top, Ui.dp(this, 32), top + band)));
            });
        }
    }

    /** Sekce zapnutých doplňků; otevírají se jako samostatná obrazovka. */
    private void updatePluginSections() {
        if (pluginSections == null) return;
        pluginSections.removeAllViews();
        for (PluginStore.Installed p : app.plugins.list()) {
            if (!p.enabled || p.pkg.section == null) continue;
            LinearLayout row = drawerRow(R.drawable.ic_grid, p.pkg.section);
            ((ImageView) row.getChildAt(0)).setColorFilter(0xFFB8C4CF);
            row.setOnClickListener(v -> {
                closeDrawer();
                startActivity(new Intent(this, PluginActivity.class).putExtra(PluginActivity.EXTRA_PLUGIN, p.pkg.id));
            });
            pluginSections.addView(row);
        }
    }

    private LinearLayout drawerItem(int icon, String label, int index) {
        LinearLayout row = drawerRow(icon, label);
        row.setOnClickListener(v -> switchTab(index));
        drawerItems.add(new DrawerItem(row, (ImageView) row.getChildAt(0), (TextView) row.getChildAt(1), index));
        return row;
    }

    private LinearLayout drawerRow(int icon, String label) {
        LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(Ui.dp(this, 20), Ui.dp(this, 14), Ui.dp(this, 20), Ui.dp(this, 14));
        row.setBackground(Ui.selectableRow(this));
        ImageView img = new ImageView(this);
        img.setImageResource(icon);
        row.addView(img, new LinearLayout.LayoutParams(Ui.dp(this, 24), Ui.dp(this, 24)));
        TextView t = Ui.text(this, label, 16, Ui.WHITE, false);
        LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        tlp.leftMargin = Ui.dp(this, 18);
        row.addView(t, tlp);
        return row;
    }

    /** Zvýrazní v draweru sekci odpovídající právě otevřené obrazovce. */
    private void updateDrawerSelection() {
        for (DrawerItem item : drawerItems) {
            boolean selected = item.index == tab;
            // Vybraná položka: bílý tučný text (8:1) a světle zelená ikona (5,6:1) na zeleném
            // podkladu; dřív zelená na zelené (1,7:1) nebyla čitelná.
            item.icon.setColorFilter(selected ? 0xFFC5E1A5 : 0xFFB8C4CF);
            item.label.setTextColor(Ui.WHITE);
            item.label.setTypeface(Typeface.DEFAULT, selected ? Typeface.BOLD : Typeface.NORMAL);
            item.row.setBackground(selected
                    ? Ui.round(0x447CB342, 0)
                    : Ui.selectableRow(this));
        }
    }

    private static final class DrawerItem {
        final LinearLayout row;
        final ImageView icon;
        final TextView label;
        final int index;

        DrawerItem(LinearLayout row, ImageView icon, TextView label, int index) {
            this.row = row;
            this.icon = icon;
            this.label = label;
            this.index = index;
        }
    }

    /** Šířka panelu: před prvním rozvržením je getWidth() 0. */
    private int drawerPanelWidth() {
        int w = drawerPanel.getWidth();
        return w > 0 ? w : drawerWidth;
    }

    /** Zobrazí vrstvu menu zasunutou (pro animaci nebo tažení prstem). */
    private void showDrawerLayer() {
        if (drawerOverlay.getVisibility() == View.VISIBLE) return;
        updateDrawerStatus();
        drawerPanel.animate().cancel();
        drawerScrim.animate().cancel();
        drawerOverlay.setAlpha(1f);
        setDrawerProgress(0f);
        drawerOverlay.setVisibility(View.VISIBLE);
    }

    /** 0 = zasunuté, 1 = vysunuté; panel jede za prstem, ztmavení roste. */
    private void setDrawerProgress(float p) {
        p = Math.max(0f, Math.min(1f, p));
        drawerPanel.setTranslationX(-drawerPanelWidth() * (1f - p));
        drawerScrim.setAlpha(p);
    }

    private float drawerProgress() {
        if (drawerOverlay == null || drawerOverlay.getVisibility() != View.VISIBLE) return 0f;
        return 1f + drawerPanel.getTranslationX() / drawerPanelWidth();
    }

    /** Tablet nebo telefon na šířku: od 720 dp je menu trvale vedle obsahu. */
    private boolean isWide() {
        return getResources().getConfiguration().screenWidthDp >= 720;
    }

    /** Přesune panel menu do trvalého sloupce vlevo (široký displej), nebo zpět do vysouvací vrstvy. */
    private void applyWideLayout() {
        if (drawerPanel == null || dockHost == null) return;
        boolean w = isWide();
        if (w == wide && drawerPanel.getParent() != null) return;
        wide = w;
        if (drawerPanel.getParent() instanceof ViewGroup) {
            ((ViewGroup) drawerPanel.getParent()).removeView(drawerPanel);
        }
        drawerPanel.animate().cancel();
        if (wide) {
            drawerOpen = false;
            drawerOverlay.setVisibility(View.GONE);
            drawerPanel.setTranslationX(0f);
            dockHost.addView(drawerPanel, new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
            dockHost.setVisibility(View.VISIBLE);
        } else {
            dockHost.setVisibility(View.GONE);
            FrameLayout.LayoutParams plp = new FrameLayout.LayoutParams(drawerWidth,
                    ViewGroup.LayoutParams.MATCH_PARENT);
            plp.gravity = Gravity.START;
            drawerOverlay.addView(drawerPanel, plp);
            drawerPanel.setTranslationX(-drawerWidth);
        }
        if (bar != null) bar.setNavVisible(this, !wide);
        updateDrawerStatus();
    }

    @Override
    public void onConfigurationChanged(android.content.res.Configuration newConfig) {
        super.onConfigurationChanged(newConfig);
        applyWideLayout();
    }

    private void openDrawer() {
        if (drawerOverlay == null || wide) return;
        showDrawerLayer();
        drawerOpen = true;
        long d = (long) (220 * (1f - drawerProgress())) + 60;
        drawerPanel.animate().cancel();
        drawerScrim.animate().cancel();
        drawerPanel.animate().translationX(0f).setDuration(d).start();
        drawerScrim.animate().alpha(1f).setDuration(d).start();
    }

    private void closeDrawer() {
        if (drawerOverlay == null || drawerOverlay.getVisibility() != View.VISIBLE) return;
        drawerOpen = false;
        long d = (long) (200 * drawerProgress()) + 60;
        drawerPanel.animate().cancel();
        drawerScrim.animate().cancel();
        drawerPanel.animate().translationX(-drawerPanelWidth()).setDuration(d)
                .withEndAction(() -> {
                    if (!drawerOpen) drawerOverlay.setVisibility(View.GONE);
                }).start();
        drawerScrim.animate().alpha(0f).setDuration(d).start();
    }

    /**
     * Gesto menu: tažení doprava z levé části obrazovky menu vysune, tažení
     * doleva otevřené menu zasune; panel jede za prstem a o konci rozhodne
     * vzdálenost nebo rychlost švihnutí. Svislé posouvání seznamů zůstává.
     */
    @Override
    public boolean dispatchTouchEvent(MotionEvent ev) {
        if (onboarding || drawerOverlay == null || wide) return super.dispatchTouchEvent(ev);
        switch (ev.getActionMasked()) {
            case MotionEvent.ACTION_DOWN: {
                drawerDrag = 0;
                dragStartX = ev.getX();
                dragStartY = ev.getY();
                int w = root.getWidth();
                // Vysunout jde tažením z levé třetiny (v Úkolech jen od kraje, kvůli přejetí řádku), zasunout odkudkoli.
                drawerCandidate = drawerOpen || dragStartX <= (tab == TAB_TASKS ? Ui.dp(this, 32) : Math.max(Ui.dp(this, 48), w / 3f));
                if (dragVelocity != null) dragVelocity.recycle();
                dragVelocity = VelocityTracker.obtain();
                dragVelocity.addMovement(ev);
                break;
            }
            case MotionEvent.ACTION_MOVE: {
                if (dragVelocity != null) dragVelocity.addMovement(ev);
                float dx = ev.getX() - dragStartX;
                float dy = ev.getY() - dragStartY;
                if (drawerDrag == 0 && drawerCandidate) {
                    int slop = ViewConfiguration.get(this).getScaledTouchSlop();
                    boolean horizontal = Math.abs(dx) > slop && Math.abs(dx) > Math.abs(dy) * 1.5f;
                    if (Math.abs(dy) > slop && !horizontal) {
                        drawerCandidate = false;
                    } else if (horizontal && ((!drawerOpen && dx > 0) || (drawerOpen && dx < 0))) {
                        drawerDrag = drawerOpen ? 2 : 1;
                        dragStartX = ev.getX();
                        showDrawerLayer();
                        drawerPanel.animate().cancel();
                        drawerScrim.animate().cancel();
                        dragStartProgress = drawerProgress();
                        // Obsah pod prstem (seznam, tlačítko) gesto pustí.
                        MotionEvent cancel = MotionEvent.obtain(ev);
                        cancel.setAction(MotionEvent.ACTION_CANCEL);
                        super.dispatchTouchEvent(cancel);
                        cancel.recycle();
                        return true;
                    }
                }
                if (drawerDrag > 0) {
                    setDrawerProgress(dragStartProgress + (ev.getX() - dragStartX) / drawerPanelWidth());
                    return true;
                }
                break;
            }
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_CANCEL: {
                if (drawerDrag > 0) {
                    float vx = 0f;
                    if (dragVelocity != null) {
                        dragVelocity.addMovement(ev);
                        dragVelocity.computeCurrentVelocity(1000);
                        vx = dragVelocity.getXVelocity();
                    }
                    float fling = ViewConfiguration.get(this).getScaledMinimumFlingVelocity() * 4f;
                    boolean open;
                    if (ev.getActionMasked() == MotionEvent.ACTION_CANCEL) open = drawerOpen;
                    else if (vx > fling) open = true;
                    else if (vx < -fling) open = false;
                    else open = drawerProgress() > 0.5f;
                    drawerDrag = 0;
                    drawerCandidate = false;
                    if (open) openDrawer();
                    else {
                        drawerOpen = true; // closeDrawer zasune i rozpracované vysouvání
                        closeDrawer();
                    }
                    return true;
                }
                drawerCandidate = false;
                break;
            }
            default:
                if (drawerDrag > 0) return true;
        }
        return super.dispatchTouchEvent(ev);
    }

    private void updateDrawerStatus() {
        if (drawerName == null) return;
        updateDrawerSelection();
        updateNetIndicators();
        drawerName.setText(prefs.name());
        int n = engine.connectionCount();
        drawerStatus.setText("ID " + NetInfo.shortId(IdentityStore.get(this).id)
                + (n > 0 ? " · " + getString(R.string.net_connections, n) : ""));
    }

    /** Ikony v menu: zelená = kanál je zde zapnutý a připravený. Navázaná spojení ukazují řádky zařízení. */
    private void updateNetIndicators() {
        if (lanIcon == null || btIcon == null) return;
        boolean lan = engine.lanReady();
        boolean blet = engine.btReady();
        lanIcon.setColorFilter(lan ? Ui.GREEN : 0xFF8FA3B5);
        btIcon.setColorFilter(blet ? Ui.GREEN : 0xFF8FA3B5);
        if (!netStateKnown || lan != lastLanOn || blet != lastBtOn) {
            netStateKnown = true;
            lastLanOn = lan;
            lastBtOn = blet;
            LogStore.log("Net", "připraveno na tomto zařízení: LAN=" + (lan ? "ano" : "ne")
                    + " BT=" + (blet ? "ano" : "ne") + " | " + engine.networkSummary());
        }
    }

    // ------------------------------------------------------------------ navigace a události

    private void openChat(String id, boolean group) {
        Intent i = new Intent(this, ChatActivity.class);
        if (group) i.putExtra(ChatActivity.EXTRA_GROUP, id);
        else i.putExtra(ChatActivity.EXTRA_PEER, id);
        startActivity(i);
    }

    private void handleIntent() {
        Intent it = getIntent();
        if (it == null) return;
        boolean requests = it.getBooleanExtra("requests", false);
        if (requests) switchTab(0);
        if (it.getBooleanExtra(EXTRA_CAST, false) && prefs.onboarded()) {
            it.removeExtra(EXTRA_CAST);
            switchTab(TAB_CAST);
        }
        if (ACTION_TASK.equals(it.getAction()) && it.getData() != null && prefs.onboarded()) {
            String[] k = it.getData().getSchemeSpecificPart().split("/");
            it.setAction(null);
            switchTab(TAB_TASKS);
            if (k.length == 2) tasksPanel.reveal(k[0], k[1]);
        }
        // Sdílený nebo otevřený soubor doplňku.
        if ((Intent.ACTION_SEND.equals(it.getAction()) || Intent.ACTION_VIEW.equals(it.getAction())) && prefs.onboarded()
                && (it.getFlags() & Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY) == 0) {
            android.net.Uri file = Intent.ACTION_VIEW.equals(it.getAction()) ? it.getData() : it.getParcelableExtra(Intent.EXTRA_STREAM);
            it.setAction(null);
            if (file != null && "content".equals(file.getScheme())) PluginSettings.install(this, file);
        }
        String key = it.getStringExtra("conv_key");
        boolean group = it.getBooleanExtra("conv_group", false);
        if (key != null && prefs.onboarded()) {
            it.removeExtra("conv_key");
            it.removeExtra("conv_group");
            String id = key.length() > 2 ? key.substring(2) : key;
            openChat(id, group || key.startsWith("g:"));
        }
    }

    @Override
    public void onBus(String event, Object data) {
        if (Bus.REFRESH.equals(event)) {
            refreshTab();
        } else if (Bus.CONNECTION.equals(event)) {
            updateDrawerStatus();
            // Semafor spojení u zařízení.
            if (tab == 0 && contactAdapter != null) contactAdapter.notifyDataSetChanged();
        } else if (Bus.TOAST.equals(event) && data instanceof String) {
            Ui.toast(this, (String) data);
        } else if (Bus.REQUEST.equals(event)) {
            if (tab != 0) switchTab(0);
        } else if (Bus.CAST.equals(event)) {
            if (tab == TAB_CAST && castPanel != null) castPanel.refresh();
        } else if (Bus.TRANSFER.equals(event) && tab == TAB_QUEUE && queueAdapter != null) {
            loadQueue();
        }
    }
}
