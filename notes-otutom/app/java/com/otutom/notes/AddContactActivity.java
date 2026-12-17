package com.otutom.notes;

import android.bluetooth.BluetoothAdapter;
import android.bluetooth.BluetoothManager;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Bitmap;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.provider.MediaStore;
import android.text.Editable;
import android.text.InputFilter;
import android.text.InputType;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.List;

import com.otutom.notes.core.Invite;
import com.otutom.notes.data.PendingRequest;
import com.otutom.notes.media.AttachmentProvider;
import com.otutom.notes.net.Engine;
import com.otutom.notes.net.NetInfo;
import com.otutom.notes.net.SeenPeer;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.InviteDialogs;
import com.otutom.notes.ui.Qr;
import com.otutom.notes.ui.Ui;

/**
 * Průvodce přidáním zařízení: hledat (LAN + Bluetooth) → klepnout → opsat
 * kód z druhého zařízení → uložit adresy. QR a ruční IP jsou zkratky.
 */
public final class AddContactActivity extends BaseActivity implements Bus.Listener {
    public static final String EXTRA_PAIR = "pair_peer";

    private static final int MODE_SEARCH = 0;
    private static final int MODE_PAIR = 1;
    private static final int MODE_SAVE = 2;
    private static final int MODE_QR = 3;

    private static final int FILTER_ALL = 0;
    private static final int FILTER_LAN = 1;
    private static final int FILTER_BT = 2;

    private static final int REQ_CAMERA = 3001;
    private static final int REQ_IMAGE = 3002;
    private static final int REQ_BT = 3003;
    private static final int REQ_BT_PERMISSION = 3004;
    private static final String STATE_CAPTURE = "capture_uri";

    private App app;
    private Engine engine;
    private Ui.AppBar bar;
    private ScrollView scroll;
    private LinearLayout contentBox;
    private LinearLayout nearbyBox;
    private Uri captureUri;
    private int mode = MODE_SEARCH;
    private int filter = FILTER_ALL;
    private boolean btPermissionAsked;
    private String lastNearbyRevision;
    private Engine.Pairing pairing;
    private int lastPairState = -1;
    private int lastPairWrong;
    private boolean lastPairConfirmed;
    private EditText codeInput;
    private TextView pairStatus;
    private TextView peerStatus;
    private Button pairButton;
    private final List<String> askedRequests = new ArrayList<>();
    /** Zaškrtnutí v kroku Uložit adresy (seznam se doplňuje, jak dorazí adresy). */
    private final java.util.Map<String, Boolean> saveChecks = new java.util.HashMap<>();
    private String saveRevision;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        app = App.get(this);
        engine = app.engine;
        // Fotoaparát je těžká aplikace – systém mezitím často ukončí naši;
        // bez uložené cesty by se vyfocený QR kód zahodil.
        if (savedInstanceState != null && savedInstanceState.getString(STATE_CAPTURE) != null) {
            captureUri = Uri.parse(savedInstanceState.getString(STATE_CAPTURE));
        }
        buildUi();
        handlePairIntent(getIntent());
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        handlePairIntent(intent);
    }

    private void handlePairIntent(Intent intent) {
        String pid = intent == null ? null : intent.getStringExtra(EXTRA_PAIR);
        if (pid == null) return;
        Engine.Pairing p = engine.pairing(pid);
        if (p != null) showPairing(p);
    }

    @Override
    protected void onSaveInstanceState(Bundle out) {
        super.onSaveInstanceState(out);
        if (captureUri != null) out.putString(STATE_CAPTURE, captureUri.toString());
    }

    @Override
    protected void onStart() {
        super.onStart();
        Bus.register(this);
        Bus.setPairScreenOpen(true);
        engine.searchNow();
    }

    @Override
    protected void onStop() {
        Bus.setPairScreenOpen(false);
        Bus.unregister(this);
        super.onStop();
    }

    @Override
    protected void onTick() {
        if (mode == MODE_PAIR) {
            refreshPairIfChanged();
            return;
        }
        if (mode == MODE_SAVE && pairing != null && pairing.peerId != null) {
            String rev = String.valueOf(engine.knownAddresses(pairing.peerId));
            if (!rev.equals(saveRevision)) showMode(MODE_SAVE);
            return;
        }
        if (mode != MODE_SEARCH || nearbyBox == null) return;
        String rev = nearbyRevision();
        if (!rev.equals(lastNearbyRevision)) fillNearby();
    }

    private String nearbyRevision() {
        StringBuilder sb = new StringBuilder();
        for (SeenPeer p : engine.seenPeers()) {
            sb.append(p.id).append(':').append(p.name).append(':')
                    .append(p.host).append(':').append(p.btMac).append(';');
        }
        sb.append(app.db.getContacts().size()).append(':').append(filter);
        return sb.toString();
    }

    private void buildUi() {
        LinearLayout root = Ui.linear(this, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);
        bar = Ui.appBar(this, R.drawable.ic_back, this::goBack,
                getString(R.string.add_device_title), null);
        root.addView(bar.root);

        scroll = new ScrollView(this);
        scroll.setBackgroundColor(Ui.BG);
        scroll.setFillViewport(true);
        contentBox = Ui.linear(this, LinearLayout.VERTICAL);
        contentBox.setPadding(Ui.dp(this, 14), Ui.dp(this, 8),
                Ui.dp(this, 14), Ui.dp(this, 24));
        scroll.addView(contentBox);
        root.addView(scroll, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        setContentView(root);
        showMode(MODE_SEARCH);
    }

    private void goBack() {
        if (mode == MODE_SEARCH) {
            finish();
        } else if (mode == MODE_PAIR) {
            if (pairing != null && pairing.active()) engine.cancelPairing(pairing);
            pairing = null;
            showMode(MODE_SEARCH);
        } else if (mode == MODE_SAVE) {
            finish();
        } else {
            showMode(MODE_SEARCH);
        }
    }

    @Override
    protected void leave(Runnable go) {
        if (mode == MODE_PAIR && pairing != null && pairing.active()) engine.cancelPairing(pairing);
        go.run();
    }

    @Override
    public void onBackPressed() {
        goBack();
    }

    private void showMode(int next) {
        mode = next;
        if (contentBox == null) return;
        contentBox.removeAllViews();
        scroll.scrollTo(0, 0);
        codeInput = null;
        pairStatus = null;
        peerStatus = null;
        pairButton = null;
        nearbyBox = null;
        if (next == MODE_PAIR) {
            bar.setTitle(getString(R.string.pair_title), null);
            buildPair();
        } else if (next == MODE_SAVE) {
            bar.setTitle(getString(R.string.pair_title), null);
            buildSave();
        } else if (next == MODE_QR) {
            bar.setTitle(getString(R.string.qr_short), null);
            buildQr();
        } else {
            bar.setTitle(getString(R.string.add_device_title), null);
            buildSearch();
        }
    }

    private LinearLayout.LayoutParams fullWidth(int topDp) {
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.topMargin = Ui.dp(this, topDp);
        return lp;
    }

    private TextView hint(String s) {
        TextView t = Ui.text(this, s, 14, Ui.TEXT2, false);
        t.setLineSpacing(Ui.dp(this, 2), 1f);
        return t;
    }

    // ------------------------------------------------------------------ hledání

    private void buildSearch() {
        ensureBluetoothPermission();

        LinearLayout top = Ui.card(this);
        Button search = Ui.button(this, getString(R.string.search_devices), true);
        search.setCompoundDrawablePadding(Ui.dp(this, 8));
        search.setOnClickListener(v -> {
            engine.searchNow();
            Ui.toast(this, getString(R.string.searching));
            fillNearby();
        });
        top.addView(search, fullWidth(0));

        LinearLayout chips = Ui.linear(this, LinearLayout.HORIZONTAL);
        chips.setGravity(Gravity.CENTER_HORIZONTAL);
        String[] labels = {getString(R.string.filter_lan_bt), "LAN", "BT"};
        for (int i = 0; i < labels.length; i++) {
            final int f = i;
            TextView chip = Ui.chip(this, labels[i], false);
            chip.setTextSize(14);
            chip.setPadding(Ui.dp(this, 14), Ui.dp(this, 6), Ui.dp(this, 14), Ui.dp(this, 6));
            if (filter == f) {
                chip.setTextColor(Ui.WHITE);
                chip.setBackground(Ui.round(Ui.GREEN, Ui.dp(this, 20)));
            }
            chip.setOnClickListener(v -> {
                filter = f;
                showMode(MODE_SEARCH);
            });
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            clp.rightMargin = Ui.dp(this, 6);
            chips.addView(chip, clp);
        }
        top.addView(chips, fullWidth(10));

        LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
        Button ip = Ui.button(this, getString(R.string.enter_ip), false);
        Button qr = Ui.button(this, getString(R.string.qr_short), false);
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        blp.rightMargin = Ui.dp(this, 8);
        row.addView(ip, blp);
        row.addView(qr, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        ip.setOnClickListener(v -> askIp());
        qr.setOnClickListener(v -> showMode(MODE_QR));
        top.addView(row, fullWidth(10));
        contentBox.addView(top);

        // Bluetooth jen když chybí – jinak žádný text navíc.
        boolean available = bluetoothAdapter() != null;
        boolean on = available && hasBluetoothPermission() && bluetoothEnabled();
        if (available && !on && filter != FILTER_LAN) {
            LinearLayout bt = Ui.card(this);
            bt.setOrientation(LinearLayout.HORIZONTAL);
            bt.setGravity(Gravity.CENTER_VERTICAL);
            TextView state = Ui.text(this, getString(hasBluetoothPermission()
                    ? R.string.bt_off_row : R.string.bt_perm_row), 16, Ui.TEXT, false);
            bt.addView(state, new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            Button enable = Ui.button(this, getString(R.string.bluetooth_enable), false);
            enable.setOnClickListener(v -> enableBluetooth());
            bt.addView(enable);
            contentBox.addView(bt);
        }

        contentBox.addView(Ui.section(this, getString(R.string.nearby_devices)));
        LinearLayout list = Ui.card(this);
        nearbyBox = Ui.linear(this, LinearLayout.VERTICAL);
        list.addView(nearbyBox);
        contentBox.addView(list);
        fillNearby();
    }

    private void fillNearby() {
        if (nearbyBox == null) return;
        lastNearbyRevision = nearbyRevision();
        nearbyBox.removeAllViews();
        List<SeenPeer> peers = new ArrayList<>();
        String self = IdentityStore.get(this).id;
        for (SeenPeer p : engine.seenPeers()) {
            if (p.id == null || p.id.equals(self)) continue;
            com.otutom.notes.data.Contact ct = app.db.getContact(p.id);
            if (ct != null && ct.accepted()) continue;
            boolean lan = p.host != null;
            boolean bt = p.btMac != null;
            if (filter == FILTER_LAN && !lan) continue;
            if (filter == FILTER_BT && !bt) continue;
            peers.add(p);
        }
        // Stejné zařízení pod starší identitou (přeinstalace, stará aplikace) se stejnou
        // adresou nebo BLE MAC: ukázat jen naposledy viděné.
        peers.sort((a, b) -> Long.compare(b.lastSeen, a.lastSeen));
        java.util.Set<String> used = new java.util.HashSet<>();
        for (java.util.Iterator<SeenPeer> it = peers.iterator(); it.hasNext(); ) {
            SeenPeer p = it.next();
            String h = p.host == null ? null : "h:" + p.host;
            String m = p.btMac == null ? null : "m:" + p.btMac.toUpperCase();
            if ((h != null && used.contains(h)) || (m != null && used.contains(m))) {
                it.remove();
                continue;
            }
            if (h != null) used.add(h);
            if (m != null) used.add(m);
        }
        if (peers.isEmpty()) {
            TextView empty = hint(getString(R.string.nearby_empty_short));
            empty.setPadding(0, Ui.dp(this, 4), 0, Ui.dp(this, 4));
            nearbyBox.addView(empty);
            return;
        }
        for (SeenPeer p : peers) {
            LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(0, Ui.dp(this, 8), 0, Ui.dp(this, 8));
            row.setBackground(Ui.selectable(this));
            String name = p.name == null || p.name.isEmpty() ? NetInfo.shortId(p.id) : p.name;
            row.addView(Ui.avatar(this, name, 44));
            LinearLayout col = Ui.linear(this, LinearLayout.VERTICAL);
            col.addView(Ui.text(this, name, 16, Ui.TEXT, true));
            LinearLayout pills = Ui.linear(this, LinearLayout.HORIZONTAL);
            if (p.host != null) {
                pills.addView(Ui.statusPill(this,
                        NetInfo.isTailscaleIp(p.host) ? "Tailscale" : "LAN", true));
            }
            if (p.btMac != null) pills.addView(Ui.statusPill(this, "BT", true));
            col.addView(pills, fullWidth(4));
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            clp.leftMargin = Ui.dp(this, 12);
            row.addView(col, clp);
            ImageView go = new ImageView(this);
            go.setImageResource(R.drawable.ic_chevron);
            go.setColorFilter(Ui.TEXT2);
            row.addView(go, new LinearLayout.LayoutParams(Ui.dp(this, 24), Ui.dp(this, 24)));
            row.setOnClickListener(v -> showPairing(engine.startPairing(p)));
            nearbyBox.addView(row);
        }
    }

    private void askIp() {
        Dialogs.prompt(this, getString(R.string.enter_ip), getString(R.string.enter_ip_hint),
                "", false, false, text -> {
                    if (NetInfo.parseHostPort(text, NetInfo.DEFAULT_PORT) == null) {
                        Ui.toast(this, getString(R.string.manual_address_invalid));
                        return;
                    }
                    Engine.Pairing p = engine.startPairingHost(text);
                    if (p != null) showPairing(p);
                });
    }

    // ------------------------------------------------------------------ párování s kódem

    private void showPairing(Engine.Pairing p) {
        if (p == null) return;
        pairing = p;
        lastPairState = -1;
        if (p.peerId != null) {
            com.otutom.notes.service.Notifier.cancel(this, "pair:" + p.peerId);
        }
        showMode(MODE_PAIR);
    }

    private void refreshPairIfChanged() {
        Engine.Pairing p = pairing;
        if (p == null) return;
        if (p.state == lastPairState) {
            // Stejná fáze: jen popisky, zadávání kódu se nepřestavuje.
            updatePairStatus();
            return;
        }
        if (p.state == Engine.Pairing.DONE) {
            lastPairState = p.state;
            Ui.toast(this, getString(R.string.contact_added));
            if (engine.knownAddresses(p.peerId).isEmpty()) openDevice(p.peerId);
            else showMode(MODE_SAVE);
            return;
        }
        showMode(MODE_PAIR);
    }

    private void updatePairStatus() {
        Engine.Pairing p = pairing;
        if (p == null || pairStatus == null) return;
        if (p.codeOk) {
            pairStatus.setText(p.localConfirmed ? getString(R.string.pair_waiting_other)
                    : getString(R.string.pair_code_ok));
            pairStatus.setTextColor(Ui.GREEN_DARK);
        } else if (p.wrong > 0) {
            pairStatus.setText(getString(R.string.pair_wrong_code, 3 - p.wrong));
            pairStatus.setTextColor(Ui.DANGER);
        } else {
            pairStatus.setText("");
        }
        pairStatus.setVisibility(pairStatus.getText().length() == 0 ? View.GONE : View.VISIBLE);
        if (pairButton != null) {
            pairButton.setEnabled(p.codeOk && !p.localConfirmed);
            pairButton.setAlpha(p.codeOk && !p.localConfirmed ? 1f : 0.45f);
        }
        if (codeInput != null && p.codeOk) codeInput.setEnabled(false);
        if (peerStatus != null) {
            peerStatus.setVisibility(p.peerConfirmed ? View.VISIBLE : View.GONE);
        }
    }

    private void buildPair() {
        Engine.Pairing p = pairing;
        if (p == null) {
            showMode(MODE_SEARCH);
            return;
        }
        lastPairState = p.state;
        lastPairWrong = p.wrong;
        lastPairConfirmed = p.peerConfirmed;

        LinearLayout card = Ui.card(this);
        card.setGravity(Gravity.CENTER_HORIZONTAL);
        String name = p.name == null || p.name.isEmpty() ? NetInfo.shortId(p.peerId) : p.name;
        card.addView(Ui.avatar(this, name, 64));
        TextView n = Ui.text(this, name, 20, Ui.TEXT, true);
        n.setGravity(Gravity.CENTER);
        card.addView(n, fullWidth(8));

        if (p.state == Engine.Pairing.FAILED) {
            TextView err = Ui.text(this, p.error == null ? getString(R.string.pair_failed) : p.error,
                    16, Ui.DANGER, false);
            err.setGravity(Gravity.CENTER);
            card.addView(err, fullWidth(14));
            Button again = Ui.button(this, getString(R.string.pair_again), true);
            again.setOnClickListener(v -> {
                pairing = null;
                showMode(MODE_SEARCH);
            });
            card.addView(again, fullWidth(16));
            contentBox.addView(card);
            return;
        }
        if (p.state != Engine.Pairing.CODES) {
            TextView wait = Ui.text(this, getString(R.string.pair_connecting), 16, Ui.TEXT2, false);
            wait.setGravity(Gravity.CENTER);
            card.addView(wait, fullWidth(14));
            android.widget.ProgressBar pb = new android.widget.ProgressBar(this);
            LinearLayout.LayoutParams plp = new LinearLayout.LayoutParams(
                    Ui.dp(this, 36), Ui.dp(this, 36));
            plp.topMargin = Ui.dp(this, 12);
            card.addView(pb, plp);
            contentBox.addView(card);
            return;
        }

        if (!p.initiator) {
            buildPairResponder(p, card, name);
            return;
        }
        contentBox.addView(card);

        LinearLayout enter = Ui.card(this);
        enter.addView(Ui.text(this, getString(R.string.pair_enter_code, name), 16, Ui.TEXT, true));
        TextView how = hint(getString(R.string.pair_enter_hint, name));
        enter.addView(how, fullWidth(4));
        codeInput = Ui.input(this, "000 000", InputType.TYPE_CLASS_NUMBER);
        codeInput.setFilters(new InputFilter[]{new InputFilter.LengthFilter(6)});
        codeInput.setTextSize(24);
        codeInput.setGravity(Gravity.CENTER);
        codeInput.setLetterSpacing(0.2f);
        enter.addView(codeInput, fullWidth(10));
        pairStatus = Ui.text(this, "", 16, Ui.TEXT2, true);
        enter.addView(pairStatus, fullWidth(8));
        codeInput.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int a, int b, int c) {}
            @Override public void onTextChanged(CharSequence s, int a, int b, int c) {}
            @Override public void afterTextChanged(Editable s) {
                Engine.Pairing cur = pairing;
                if (cur == null || cur.codeOk || s.length() != 6) return;
                // Po 6. číslici hned ověřit; správný kód zároveň potvrzuje párování.
                if (engine.checkPairCode(cur, s.toString())) {
                    hideKeyboard();
                    engine.confirmPairing(cur);
                } else if (cur.active()) {
                    // Špatný kód: smazat a nechat zadat znovu.
                    codeInput.post(() -> {
                        if (codeInput != null) codeInput.setText("");
                    });
                }
                updatePairStatus();
            }
        });
        peerStatus = null;
        pairButton = null;
        contentBox.addView(enter);
        updatePairStatus();
        codeInput.requestFocus();
        codeInput.postDelayed(() -> {
            try {
                android.view.inputmethod.InputMethodManager imm =
                        (android.view.inputmethod.InputMethodManager)
                                getSystemService(Context.INPUT_METHOD_SERVICE);
                if (imm != null && codeInput != null) {
                    imm.showSoftInput(codeInput, android.view.inputmethod.InputMethodManager.SHOW_IMPLICIT);
                }
            } catch (Throwable ignored) {
            }
        }, 250);
    }

    /** Druhé zařízení: vědomé „Přijmout“, teprve pak se ukáže kód k opsání. */
    private void buildPairResponder(Engine.Pairing p, LinearLayout card, String name) {
        codeInput = null;
        pairButton = null;
        peerStatus = null;
        pairStatus = null;
        if (!p.localConfirmed) {
            TextView ask = Ui.text(this, getString(R.string.pair_incoming_ask, name), 16, Ui.TEXT, false);
            ask.setGravity(Gravity.CENTER);
            card.addView(ask, fullWidth(12));
            Button accept = Ui.button(this, getString(R.string.pair_accept), true);
            accept.setOnClickListener(v -> {
                engine.confirmPairing(pairing);
                showMode(MODE_PAIR);
            });
            card.addView(accept, fullWidth(16));
            Button reject = Ui.button(this, getString(R.string.pair_reject), false);
            reject.setOnClickListener(v -> {
                engine.cancelPairing(pairing);
                pairing = null;
                showMode(MODE_SEARCH);
            });
            card.addView(reject, fullWidth(8));
            contentBox.addView(card);
            return;
        }
        TextView label = Ui.text(this, getString(R.string.pair_show_code, name), 16, Ui.TEXT, true);
        label.setGravity(Gravity.CENTER);
        card.addView(label, fullWidth(16));
        TextView mine = Ui.text(this, groupCode(p.myCode), 40, Ui.TEXT, true);
        mine.setGravity(Gravity.CENTER);
        mine.setLetterSpacing(0.08f);
        card.addView(mine, fullWidth(4));
        TextView wait = hint(getString(R.string.pair_show_code_wait));
        wait.setGravity(Gravity.CENTER);
        card.addView(wait, fullWidth(8));
        contentBox.addView(card);
    }

    private void hideKeyboard() {
        try {
            android.view.inputmethod.InputMethodManager imm =
                    (android.view.inputmethod.InputMethodManager)
                            getSystemService(Context.INPUT_METHOD_SERVICE);
            if (imm != null && codeInput != null) imm.hideSoftInputFromWindow(codeInput.getWindowToken(), 0);
        } catch (Throwable ignored) {
        }
    }

    private static String groupCode(String code) {
        if (code == null || code.length() != 6) return code == null ? "" : code;
        return code.substring(0, 3) + " " + code.substring(3);
    }

    // ------------------------------------------------------------------ uložení adres

    private void buildSave() {
        Engine.Pairing p = pairing;
        if (p == null || p.peerId == null) {
            finish();
            return;
        }
        LinearLayout card = Ui.card(this);
        card.addView(Ui.text(this, getString(R.string.pair_save_addresses), 18, Ui.TEXT, true));
        List<CheckBox> boxes = new ArrayList<>();
        com.otutom.notes.data.Contact cur = app.db.getContact(p.peerId);
        for (String label : engine.knownAddresses(p.peerId)) {
            if (cur != null && cur.saved.contains(label)) continue;
            com.otutom.notes.net.HostPort hp = NetInfo.parseHostPort(label, NetInfo.DEFAULT_PORT);
            if (hp == null) continue;
            CheckBox cb = new CheckBox(this);
            cb.setText(label + (NetInfo.isTailscaleIp(hp.host) ? "  · Tailscale" : ""));
            cb.setTextSize(16);
            cb.setTextColor(Ui.TEXT);
            Boolean was = saveChecks.get(label);
            cb.setChecked(was != null ? was
                    : NetInfo.isPrivateIpv4(hp.host) || NetInfo.isTailscaleIp(hp.host));
            cb.setOnCheckedChangeListener((v, on) -> saveChecks.put(label, on));
            cb.setTag(label);
            boxes.add(cb);
            card.addView(cb, fullWidth(6));
        }
        saveRevision = String.valueOf(engine.knownAddresses(p.peerId));
        if (boxes.isEmpty()) {
            openDevice(p.peerId);
            return;
        }
        contentBox.addView(card);
        LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
        Button skip = Ui.button(this, getString(R.string.skip), false);
        Button save = Ui.button(this, getString(R.string.save), true);
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        blp.rightMargin = Ui.dp(this, 8);
        row.addView(skip, blp);
        row.addView(save, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        contentBox.addView(row);
        final String pid = p.peerId;
        skip.setOnClickListener(v -> openDevice(pid));
        save.setOnClickListener(v -> {
            com.otutom.notes.data.Contact ct = app.db.getContact(pid);
            List<String> saved = new ArrayList<>(ct == null ? new ArrayList<>() : ct.saved);
            for (CheckBox cb : boxes) {
                String a = (String) cb.getTag();
                if (cb.isChecked() && !saved.contains(a)) saved.add(a);
            }
            engine.setSavedAddresses(pid, saved);
            openDevice(pid);
        });
    }

    /** Po spárování rovnou do přímého chatu s novým zařízením. */
    private void openDevice(String peerId) {
        if (peerId != null) {
            startActivity(new Intent(this, ChatActivity.class)
                    .putExtra(ChatActivity.EXTRA_PEER, peerId));
        }
        finish();
    }

    // ------------------------------------------------------------------ QR

    private void buildQr() {
        LinearLayout mine = Ui.card(this);
        mine.setGravity(Gravity.CENTER_HORIZONTAL);
        mine.addView(Ui.text(this, getString(R.string.qr_mine), 16, Ui.TEXT, true));
        try {
            final String code = engine.createInvite();
            addQr(mine, code, 260);
            LinearLayout buttons = Ui.linear(this, LinearLayout.HORIZONTAL);
            Button share = Ui.button(this, getString(R.string.share_invite), false);
            Button copy = Ui.button(this, getString(R.string.copy), false);
            LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            blp.rightMargin = Ui.dp(this, 8);
            buttons.addView(share, blp);
            buttons.addView(copy, new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            share.setOnClickListener(v -> InviteDialogs.share(this, code));
            copy.setOnClickListener(v -> Ui.copy(this, "Notes OtuTom", code));
            mine.addView(buttons, fullWidth(12));
        } catch (Throwable t) {
            mine.addView(Ui.text(this, getString(R.string.error) + ": " + t.getMessage(),
                    14, Ui.DANGER, false));
        }
        contentBox.addView(mine);

        LinearLayout other = Ui.card(this);
        Button scan = Ui.button(this, getString(R.string.nearby_scan), true);
        scan.setOnClickListener(v -> scanCamera());
        other.addView(scan, fullWidth(0));
        LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
        Button pick = Ui.button(this, getString(R.string.qr_from_image), false);
        Button paste = Ui.button(this, getString(R.string.paste_code), false);
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        blp.rightMargin = Ui.dp(this, 8);
        row.addView(pick, blp);
        row.addView(paste, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        pick.setOnClickListener(v -> pickImage());
        paste.setOnClickListener(v -> Dialogs.prompt(this, getString(R.string.paste_code),
                "notesotutom://i/…", Ui.clipboard(this), true, false, this::addCode));
        other.addView(row, fullWidth(8));
        contentBox.addView(other);
    }

    /** Naskenovaný kód: druhá strana jen potvrdí „Přidat?“. */
    private void addCode(String code) {
        if (code == null || code.trim().isEmpty()) return;
        final Invite inv;
        try {
            inv = Invite.parse(code.trim());
        } catch (Throwable t) {
            Ui.toast(this, getString(R.string.invalid_invite));
            return;
        }
        if (inv.isResponse()) {
            // Odpověď ze starší verze aplikace – dokončí výměnu.
            submitInvite(code);
            return;
        }
        String name = inv.name.isEmpty() ? NetInfo.shortId(inv.peerId) : inv.name;
        String check = Engine.qrCheckCode(inv.pub, IdentityStore.get(this).pub);
        Dialogs.confirm(this, getString(R.string.add_device_q, name),
                check == null ? getString(R.string.qr_add_hint)
                        : getString(R.string.qr_add_code, groupCode(check), name),
                getString(R.string.add), () -> submitInvite(code));
    }

    private void submitInvite(String code) {
        try {
            Invite inv = engine.addContactFromInvite(code.trim());
            if (!inv.isResponse()) Ui.toast(this, getString(R.string.qr_sent_confirm_other));
            finish();
        } catch (IllegalArgumentException e) {
            String m = e.getMessage();
            int msg = "self".equals(m) ? R.string.invite_self
                    : "invite-token".equals(m) ? R.string.invite_token_invalid
                    : R.string.invalid_invite;
            Ui.toast(this, getString(msg));
        } catch (Throwable t) {
            Ui.toast(this, getString(R.string.invalid_invite));
        }
    }

    /** Někdo naskenoval náš QR: zeptat se hned tady. */
    private void askPendingRequests() {
        for (PendingRequest r : app.db.getPendingRequests()) {
            if (askedRequests.contains(r.peerId)) continue;
            askedRequests.add(r.peerId);
            String name = r.name == null ? NetInfo.shortId(r.peerId) : r.name;
            String check = Engine.qrCheckCode(IdentityStore.get(this).pub, r.pub);
            new Dialogs.Builder(this)
                    .setTitle(getString(R.string.add_device_q, name))
                    .setMessage(check == null ? "" : getString(R.string.qr_request_code, groupCode(check), name))
                    .setPositiveButton(R.string.add, (d, w) -> {
                        engine.acceptRequest(r.peerId);
                        finish();
                    })
                    .setNegativeButton(R.string.decline, (d, w) -> engine.declineRequest(r.peerId))
                    .show();
        }
    }

    @Override
    public void onBus(String event, Object data) {
        if (Bus.REFRESH.equals(event) || Bus.CONNECTION.equals(event)) {
            if (mode == MODE_SEARCH) fillNearby();
        } else if (Bus.PAIR.equals(event)) {
            if (mode == MODE_PAIR && data == pairing) {
                refreshPairIfChanged();
            } else if (data instanceof Engine.Pairing) {
                Engine.Pairing p = (Engine.Pairing) data;
                // Příchozí párování ukážeme, když zrovna nic nepárujeme.
                if (!p.initiator && p.active() && (mode == MODE_SEARCH || mode == MODE_QR)) {
                    showPairing(p);
                }
            }
        } else if (Bus.REQUEST.equals(event)) {
            askPendingRequests();
        } else if (Bus.TOAST.equals(event) && data instanceof String) {
            Ui.toast(this, (String) data);
        }
    }

    // ------------------------------------------------------------------ Bluetooth

    private BluetoothAdapter bluetoothAdapter() {
        try {
            BluetoothManager bm = (BluetoothManager) getSystemService(Context.BLUETOOTH_SERVICE);
            return bm == null ? null : bm.getAdapter();
        } catch (Throwable t) {
            return null;
        }
    }

    private boolean bluetoothEnabled() {
        try {
            BluetoothAdapter a = bluetoothAdapter();
            return a != null && a.isEnabled();
        } catch (Throwable t) {
            return false;
        }
    }

    private void enableBluetooth() {
        String[] missing = missingBluetoothPermissions();
        if (missing.length > 0) {
            btPermissionAsked = true;
            requestPermissions(missing, REQ_BT_PERMISSION);
            return;
        }
        try {
            startActivityForResult(
                    new Intent(BluetoothAdapter.ACTION_REQUEST_ENABLE), REQ_BT);
        } catch (Throwable t) {
            Ui.toast(this, getString(R.string.bluetooth_unavailable));
        }
    }

    private String[] missingBluetoothPermissions() {
        List<String> p = new ArrayList<>();
        try {
            if (Build.VERSION.SDK_INT >= 31) {
                if (checkSelfPermission(android.Manifest.permission.BLUETOOTH_CONNECT)
                        != PackageManager.PERMISSION_GRANTED) {
                    p.add(android.Manifest.permission.BLUETOOTH_CONNECT);
                }
                if (checkSelfPermission(android.Manifest.permission.BLUETOOTH_SCAN)
                        != PackageManager.PERMISSION_GRANTED) {
                    p.add(android.Manifest.permission.BLUETOOTH_SCAN);
                }
                if (checkSelfPermission(android.Manifest.permission.BLUETOOTH_ADVERTISE)
                        != PackageManager.PERMISSION_GRANTED) {
                    p.add(android.Manifest.permission.BLUETOOTH_ADVERTISE);
                }
            } else {
                if (checkSelfPermission(android.Manifest.permission.BLUETOOTH)
                        != PackageManager.PERMISSION_GRANTED) {
                    p.add(android.Manifest.permission.BLUETOOTH);
                }
                if (checkSelfPermission(android.Manifest.permission.ACCESS_FINE_LOCATION)
                        != PackageManager.PERMISSION_GRANTED) {
                    p.add(android.Manifest.permission.ACCESS_FINE_LOCATION);
                }
            }
        } catch (Throwable ignored) {
        }
        return p.toArray(new String[0]);
    }

    private boolean hasBluetoothPermission() {
        return missingBluetoothPermissions().length == 0;
    }

    private void ensureBluetoothPermission() {
        try {
            if (btPermissionAsked) return;
            String[] missing = missingBluetoothPermissions();
            if (missing.length == 0) return;
            btPermissionAsked = true;
            requestPermissions(missing, REQ_BT_PERMISSION);
        } catch (Throwable ignored) {
        }
    }

    private void addQr(LinearLayout parent, String code, int maxDp) {
        int widthPx = getResources().getDisplayMetrics().widthPixels;
        int size = Math.min(Ui.dp(this, maxDp), (int) (widthPx * 0.66f));
        size = Math.max(Ui.dp(this, 150), size);
        ImageView qr = new ImageView(this);
        qr.setScaleType(ImageView.ScaleType.FIT_CENTER);
        qr.setBackgroundColor(0xFFFFFFFF);
        int qp = Ui.dp(this, 8);
        qr.setPadding(qp, qp, qp, qp);
        LinearLayout.LayoutParams qlp = new LinearLayout.LayoutParams(size, size);
        qlp.gravity = Gravity.CENTER_HORIZONTAL;
        qlp.topMargin = Ui.dp(this, 8);
        try {
            Bitmap bmp = Qr.encode(code, Math.max(480, size));
            qr.setImageBitmap(bmp);
            parent.addView(qr, qlp);
        } catch (Throwable t) {
            String m = t.getMessage() == null ? t.getClass().getSimpleName() : t.getMessage();
            TextView err = Ui.text(this, getString(R.string.qr_generate_failed, m),
                    12, Ui.DANGER, false);
            err.setGravity(Gravity.CENTER);
            parent.addView(err);
        }
    }

    // ------------------------------------------------------------------ QR a kódy

    /** Živé skenování QR (QrScanActivity): kód se načte sám, bez fotky. */
    private void scanCamera() {
        if (!getPackageManager().hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY)) {
            Ui.toast(this, getString(R.string.camera_unavailable));
            return;
        }
        startActivityForResult(new Intent(this, QrScanActivity.class), REQ_CAMERA);
    }

    private void pickImage() {
        Intent i = new Intent(Intent.ACTION_GET_CONTENT);
        i.addCategory(Intent.CATEGORY_OPENABLE);
        i.setType("image/*");
        try {
            startActivityForResult(Intent.createChooser(i,
                    getString(R.string.pick_qr_image)), REQ_IMAGE);
        } catch (Throwable t) {
            Ui.toast(this, getString(R.string.no_app_for_file));
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == REQ_BT) {
            if (mode == MODE_SEARCH) showMode(MODE_SEARCH);
            return;
        }
        if (resultCode != RESULT_OK) return;
        if (requestCode == REQ_CAMERA) {
            String code = data == null ? null : data.getStringExtra(QrScanActivity.EXTRA_QR);
            if (code != null) addCode(code);
        } else if (requestCode == REQ_IMAGE && data != null && data.getData() != null) {
            Uri uri = data.getData();
            decodeFileAsync(copyToCache(uri));
        }
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions,
                                           int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == REQ_BT_PERMISSION && mode == MODE_SEARCH) {
            // Po udělení oprávnění může být BLE služba ještě zastavená.
            engine.applySettings();
            showMode(MODE_SEARCH);
        }
    }

    private void decodeFileAsync(File f) {
        if (f == null || !f.isFile()) {
            Ui.toast(this, getString(R.string.qr_not_found));
            return;
        }
        Dialogs.Box pd = Dialogs.progress(this, getString(R.string.loading));
        new Thread(() -> {
            String code = Qr.decodeFile(f);
            f.delete(); // dočasná fotka / kopie obrázku – dřív zůstávaly v cache
            runOnUiThread(() -> {
                if (isFinishing() || isDestroyed()) return;
                try {
                    pd.dismiss();
                } catch (Throwable ignored) {
                }
                if (code == null) {
                    Ui.toast(this, getString(R.string.qr_not_found));
                } else {
                    addCode(code);
                }
            });
        }, "vatra-qr").start();
    }

    private File copyToCache(Uri uri) {
        try {
            File f = File.createTempFile("vatra-qr-", ".jpg", getCacheDir());
            try (InputStream in = getContentResolver().openInputStream(uri);
                 FileOutputStream out = new FileOutputStream(f)) {
                if (in == null) return null;
                byte[] buf = new byte[32 * 1024];
                int n;
                while ((n = in.read(buf)) > 0) out.write(buf, 0, n);
            }
            return f;
        } catch (Throwable t) {
            return null;
        }
    }

}
