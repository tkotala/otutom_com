package com.otutom.notes.ui;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Bitmap;
import android.net.Uri;
import android.text.InputType;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.io.File;
import java.io.InputStream;
import java.security.SecureRandom;
import java.util.List;
import java.util.Locale;

import com.otutom.notes.LogStore;
import com.otutom.notes.R;
import com.otutom.notes.cast.CastHub;
import com.otutom.notes.core.Cast;
import com.otutom.notes.core.Crypto;
import com.otutom.notes.media.AttachmentProvider;
import com.otutom.notes.media.AttachmentStore;
import com.otutom.notes.service.CastService;

/** Obsah sekce Vysílání: založení kanálu, adresa pro prohlížeč a sdílené položky. */
public final class CastPanel {
    private static final int MATCH = ViewGroup.LayoutParams.MATCH_PARENT;
    private static final int WRAP = ViewGroup.LayoutParams.WRAP_CONTENT;

    private final Activity a;
    private final CastHub hub;
    private final Runnable pickFile;
    private final Runnable stateChanged;
    private final LinearLayout col;
    private final ScrollView scroll;
    private int selected;
    private boolean working;
    private String shown = "";

    public CastPanel(Activity a, Runnable pickFile, Runnable stateChanged) {
        this.a = a;
        this.pickFile = pickFile;
        this.stateChanged = stateChanged;
        hub = CastService.hub(a);
        col = Ui.linear(a, LinearLayout.VERTICAL);
        col.setPadding(dp(14), dp(14), dp(14), dp(96));
        scroll = new ScrollView(a);
        scroll.setBackgroundColor(Ui.BG);
        scroll.addView(col);
        refresh();
    }

    public View view() { return scroll; }

    private int dp(int v) { return Ui.dp(a, v); }

    private CastHub.Channel channel() {
        List<CastHub.Channel> all = hub.channels();
        for (CastHub.Channel c : all) if (c.number == selected) return c;
        if (all.isEmpty()) return null;
        selected = all.get(0).number;
        return all.get(0);
    }

    /** Překreslí jen při změně; volá se i každou sekundu kvůli adrese a průběhu stahování. */
    public void refresh() {
        CastHub.Channel c = channel();
        List<String> urls = c == null ? null : hub.urls();
        StringBuilder key = new StringBuilder();
        if (c == null) {
            key.append("start ").append(working);
        } else {
            key.append(c.number).append(hub.channels().size()).append(urls).append(hub.people(c));
            for (Cast.Item i : hub.items(c)) {
                key.append('\n').append(Crypto.hex(i.id)).append(i.version).append(Crypto.hex(i.writer))
                        .append(hub.file(i) != null).append(hub.progress(c, i)).append(hub.needsNetwork(c, i));
            }
        }
        if (key.toString().equals(shown)) return;
        boolean first = shown.isEmpty();
        boolean wasStart = shown.startsWith("start");
        shown = key.toString();
        col.removeAllViews();
        if (c == null) {
            buildStart();
        } else {
            CastService.refreshNotification(a, urls.isEmpty() ? "" : urls.get(0));
            buildRoom(c, urls);
        }
        if (!first && wasStart != (c == null)) stateChanged.run();
    }

    // ---------------------------------------------------------------- založení

    private void buildStart() {
        LinearLayout card = card();
        card.addView(Ui.text(a, a.getString(R.string.cast_intro), 16, Ui.TEXT, false));
        EditText pw = passwordInput();
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(MATCH, WRAP);
        lp.topMargin = dp(14);
        card.addView(pw, lp);
        Button random = Ui.button(a, a.getString(R.string.cast_random), false);
        random.setOnClickListener(v -> {
            pw.setText(randomPin());
            pw.setSelection(pw.length());
        });
        card.addView(random, top(10));
        Button start = Ui.button(a, a.getString(working ? R.string.cast_starting : R.string.cast_start), true);
        start.setEnabled(!working);
        start.setOnClickListener(v -> open(pw.getText().toString()));
        card.addView(start, top(10));
        col.addView(card);
    }

    private EditText passwordInput() {
        return Ui.input(a, a.getString(R.string.cast_password_hint),
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD);
    }

    private static String randomPin() {
        return String.format(Locale.ROOT, "%08d", new SecureRandom().nextInt(100_000_000));
    }

    private void open(String password) {
        if (working) return;
        if (!Cast.passwordOk(password)) {
            Ui.toast(a, a.getString(R.string.cast_password_short));
            return;
        }
        working = true;
        if (hub.channels().isEmpty()) refresh();
        else Ui.toast(a, a.getString(R.string.cast_starting));
        new Thread(() -> {
            String problem = null;
            try {
                if (!CastService.open(a.getApplicationContext(), password)) problem = a.getString(R.string.cast_same_password);
            } catch (Exception e) {
                LogStore.warn("Cast", "start", e);
                problem = a.getString(R.string.cast_failed, e.getMessage());
            }
            String message = problem;
            a.runOnUiThread(() -> {
                working = false;
                List<CastHub.Channel> all = hub.channels();
                if (message != null) Ui.toast(a, message);
                else if (!all.isEmpty()) selected = all.get(all.size() - 1).number;
                refresh();
            });
        }, "cast-start").start();
    }

    // ---------------------------------------------------------------- běžící kanál

    private void buildRoom(CastHub.Channel c, List<String> urls) {
        List<CastHub.Channel> all = hub.channels();
        if (all.size() > 1) {
            LinearLayout chips = Ui.linear(a, LinearLayout.HORIZONTAL);
            for (CastHub.Channel o : all) {
                Button b = Ui.button(a, a.getString(R.string.cast_channel, o.number), o == c);
                b.setOnClickListener(v -> {
                    selected = o.number;
                    refresh();
                });
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, WRAP, 1f);
                lp.setMargins(dp(2), 0, dp(2), dp(10));
                chips.addView(b, lp);
            }
            col.addView(chips);
        }

        LinearLayout card = card();
        card.addView(Ui.text(a, a.getString(R.string.cast_open_in_browser), 14, Ui.TEXT2, false));
        if (urls.isEmpty()) {
            card.addView(Ui.text(a, a.getString(R.string.cast_no_network), 16, Ui.WARN, true));
        }
        for (int i = 0; i < Math.min(3, urls.size()); i++) {
            String url = urls.get(i);
            TextView t = Ui.text(a, url, i == 0 ? 20 : 16, Ui.LINK, i == 0);
            t.setPadding(0, dp(6), 0, dp(6));
            t.setBackground(Ui.selectable(a));
            t.setOnClickListener(v -> qr(url));
            card.addView(t);
        }
        card.addView(Ui.text(a, a.getString(R.string.cast_password, c.password), 16, Ui.TEXT, false));
        List<String> people = hub.people(c);
        TextView who = Ui.text(a, people.isEmpty() ? a.getString(R.string.cast_nobody)
                : a.getString(R.string.cast_connected, TextUtils.join(", ", people)), 14, Ui.TEXT2, false);
        who.setPadding(0, dp(6), 0, 0);
        card.addView(who);
        Button stop = Ui.button(a, a.getString(all.size() > 1 ? R.string.cast_stop_channel : R.string.cast_stop), false);
        stop.setOnClickListener(v -> stop(c));
        card.addView(stop, top(12));
        col.addView(card);

        List<Cast.Item> items = hub.items(c);
        if (items.isEmpty()) {
            TextView empty = Ui.text(a, a.getString(R.string.cast_empty), 16, Ui.TEXT2, false);
            empty.setGravity(Gravity.CENTER);
            empty.setPadding(dp(16), dp(28), dp(16), 0);
            col.addView(empty);
        }
        for (Cast.Item i : items) col.addView(row(c, i), top(10));
    }

    private View row(CastHub.Channel c, Cast.Item i) {
        LinearLayout card = card();
        card.setForeground(Ui.selectable(a));
        if (!i.title.isEmpty()) {
            card.addView(Ui.text(a, i.kind == Cast.KIND_FILE ? "📎 " + i.title : i.title, 16, Ui.TEXT, true));
        }
        if (i.kind != Cast.KIND_FILE) {
            TextView body = Ui.text(a, i.text, 16, i.kind == Cast.KIND_LINK ? Ui.LINK : Ui.TEXT, false);
            body.setMaxLines(8);
            body.setEllipsize(TextUtils.TruncateAt.END);
            card.addView(body);
        }
        String meta = i.author + " · " + Ui.dateTime(i.time);
        if (i.kind == Cast.KIND_FILE) {
            int p = hub.progress(c, i);
            meta = AttachmentStore.humanSize(i.size) + " · " + meta + (hub.file(i) != null ? ""
                    : " · " + (p < 0 ? a.getString(hub.needsNetwork(c, i) ? R.string.cast_file_network : R.string.cast_file_waiting) : a.getString(R.string.cast_file_progress, p)));
        }
        TextView m = Ui.text(a, meta, 13, Ui.TEXT2, false);
        m.setPadding(0, dp(4), 0, 0);
        card.addView(m);
        card.setOnClickListener(v -> actions(c, i));
        return card;
    }

    private void actions(CastHub.Channel c, Cast.Item i) {
        boolean file = i.kind == Cast.KIND_FILE;
        if (file && hub.file(i) == null) {
            confirmDelete(c, i, a.getString(R.string.cast_file_waiting_long));
            return;
        }
        int[] labels = file ? new int[]{R.string.cast_open, R.string.download, R.string.share, R.string.delete}
                // Druh položky určuje odesílatel; otevřít se smí jen webová adresa.
                : CastHub.isLink(i.text) ? new int[]{R.string.copy, R.string.cast_open, R.string.cast_edit, R.string.delete}
                : new int[]{R.string.copy, R.string.cast_edit, R.string.delete};
        CharSequence[] names = new CharSequence[labels.length];
        for (int k = 0; k < names.length; k++) names[k] = a.getString(labels[k]);
        new Dialogs.Builder(a).setItems(names, (d, which) -> {
            int l = labels[which];
            if (l == R.string.delete) confirmDelete(c, i, a.getString(R.string.cast_delete_all));
            else if (l == R.string.copy) Ui.copy(a, a.getString(R.string.nav_cast), i.text);
            else if (l == R.string.cast_edit) edit(c, i);
            else if (l == R.string.download) save(i);
            else if (l == R.string.share) send(i, Intent.ACTION_SEND);
            else send(i, Intent.ACTION_VIEW);
        }).show();
    }

    private void save(Cast.Item i) {
        File f = hub.file(i);
        if (f == null) return;
        new Thread(() -> AttachmentStore.saveToDownloads(a.getApplicationContext(), f, i.title, mime(i)), "cast-save").start();
    }

    private static String mime(Cast.Item i) {
        return i.mime.isEmpty() ? AttachmentStore.mimeFromName(i.title) : i.mime;
    }

    private void send(Cast.Item i, String action) {
        Intent it = new Intent(action);
        if (i.kind == Cast.KIND_LINK) {
            it.setData(Uri.parse(i.text));
        } else {
            Uri uri = AttachmentProvider.castUri(i);
            if (Intent.ACTION_SEND.equals(action)) it.setType(mime(i)).putExtra(Intent.EXTRA_STREAM, uri);
            else it.setDataAndType(uri, mime(i));
            it.setClipData(android.content.ClipData.newRawUri("", uri));
            it.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        }
        try {
            a.startActivity(Intent.ACTION_SEND.equals(action) ? Intent.createChooser(it, a.getString(R.string.share)) : it);
        } catch (RuntimeException e) {
            Ui.toast(a, a.getString(R.string.no_app_for_file));
        }
    }

    private void confirmDelete(CastHub.Channel c, Cast.Item i, String message) {
        Dialogs.confirm(a, i.title.isEmpty() ? a.getString(R.string.delete) : i.title, message,
                a.getString(R.string.delete), () -> work(() -> hub.delete(c, i.id)));
    }

    private void edit(CastHub.Channel c, Cast.Item i) {
        Dialogs.prompt(a, a.getString(i == null ? R.string.cast_add_text : R.string.cast_edit), a.getString(R.string.cast_text_hint),
                i == null ? null : i.text, true, false, s -> {
                    if (!s.trim().isEmpty()) work(() -> hub.putText(c, i == null ? null : i.id, i == null ? "" : i.title, s));
                });
    }

    /** Uzel čeká na zámek a na disk, proto mimo UI vlákno. */
    private static void work(Runnable r) { new Thread(r, "cast-work").start(); }

    private void stop(CastHub.Channel c) {
        Dialogs.confirm(a, a.getString(R.string.cast_stop_q), a.getString(R.string.cast_stop_text),
                a.getString(R.string.cast_stop), () -> work(() -> {
                    if (hub.channels().size() > 1) hub.removeChannel(c);
                    else CastService.close(a.getApplicationContext());
                }));
    }

    private void qr(String url) {
        try {
            Bitmap bmp = Qr.encode(url, dp(260));
            ImageView img = new ImageView(a);
            img.setImageBitmap(bmp);
            img.setContentDescription(url);
            img.setPadding(dp(16), dp(12), dp(16), dp(4));
            new Dialogs.Builder(a).setTitle(url).setView(img)
                    .setPositiveButton(R.string.copy, (d, w) -> Ui.copy(a, a.getString(R.string.nav_cast), url))
                    .setNegativeButton(R.string.close, null).show();
        } catch (Exception e) {
            Ui.copy(a, a.getString(R.string.nav_cast), url);
        }
    }

    // ---------------------------------------------------------------- přidávání

    public boolean running() { return channel() != null; }

    public void add() {
        CastHub.Channel c = channel();
        if (c == null) return;
        boolean more = hub.channels().size() < Cast.MAX_CHANNELS;
        CharSequence[] names = more
                ? new CharSequence[]{a.getString(R.string.cast_add_text), a.getString(R.string.cast_add_file), a.getString(R.string.cast_add_channel)}
                : new CharSequence[]{a.getString(R.string.cast_add_text), a.getString(R.string.cast_add_file)};
        new Dialogs.Builder(a).setItems(names, (d, which) -> {
            if (which == 0) edit(c, null);
            else if (which == 1) pickFile.run();
            else Dialogs.prompt(a, a.getString(R.string.cast_add_channel), a.getString(R.string.cast_password_hint),
                    randomPin(), false, false, this::open);
        }).show();
    }

    public void filePicked(Uri uri) {
        CastHub.Channel c = channel();
        if (c == null) return;
        Ui.toast(a, a.getString(R.string.loading));
        work(() -> {
            String problem = null;
            try (InputStream in = a.getContentResolver().openInputStream(uri)) {
                String name = AttachmentStore.queryName(a, uri);
                String type = a.getContentResolver().getType(uri);
                if (!hub.putFile(c, name, type, in)) problem = a.getString(R.string.cast_file_failed, "");
            } catch (Exception e) {
                LogStore.warn("Cast", "soubor", e);
                problem = a.getString(R.string.cast_file_failed, e.getMessage());
            }
            if (problem != null) {
                String s = problem;
                a.runOnUiThread(() -> Ui.toast(a, s));
            }
        });
    }

    private LinearLayout card() {
        LinearLayout l = Ui.linear(a, LinearLayout.VERTICAL);
        l.setPadding(dp(16), dp(14), dp(16), dp(14));
        l.setBackground(Ui.round(Ui.CARD, dp(12)));
        l.setLayoutParams(new LinearLayout.LayoutParams(MATCH, WRAP));
        return l;
    }

    private LinearLayout.LayoutParams top(int margin) {
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(MATCH, WRAP);
        lp.topMargin = dp(margin);
        return lp;
    }
}
