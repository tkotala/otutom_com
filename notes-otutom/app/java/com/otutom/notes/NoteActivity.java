package com.otutom.notes;

import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.text.Editable;
import android.text.InputType;
import android.text.Spanned;
import android.text.TextWatcher;
import android.text.style.StyleSpan;
import android.text.style.URLSpan;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.EditText;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

import com.otutom.notes.data.Group;
import com.otutom.notes.data.Note;
import com.otutom.notes.Bus;
import com.otutom.notes.media.AttachmentStore;
import com.otutom.notes.media.PreparedAttachment;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.NoteEditText;
import com.otutom.notes.ui.NoteMarkup;
import com.otutom.notes.ui.Ui;

/** Editor poznámky: název jako H1, formátovací lišta a obsah s vloženými objekty. */
public final class NoteActivity extends BaseActivity implements Bus.Listener {
    public static final String EXTRA_NOTEBOOK = "notebook";
    public static final String EXTRA_NOTE = "note";

    private static final int REQ_IMAGE = 310;
    private static final int REQ_FILE = 311;

    private App app;
    private Group notebook;
    private String notebookId;
    private Note note;
    private String noteId;
    /** Štítky zadané u dosud neuložené poznámky – zapíšou se při prvním uložení. */
    private List<String> pendingTags;

    private Ui.AppBar bar;
    private EditText title;
    private NoteEditText body;
    private NoteMarkup.Style style;
    private boolean loading;
    private boolean spacingUpdate;
    private boolean dirty;
    private String initialTitle = "";
    private String initialContent = "";
    private int insertAt = -1;
    /** Pozice právě napsaného Enteru (pokračování seznamu), jinak -1. */
    private int pendingEnter = -1;
    /** Backspace smazal mezeru za značkou seznamu → smazat i zbytek značky. */
    private int pendingPrefixStart = -1;
    private int pendingPrefixLength;
    private boolean listUpdate;

    private static final int LIST_BULLET = 1;
    private static final int LIST_NUMBER = 2;
    private static final int LIST_TASK = 3;

    private static final String STATE_DRAFT = "note_draft";
    private static final String STATE_NOTE_ID = "note_id";
    private static final String STATE_INSERT_AT = "insert_at";

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        app = App.get(this);
        notebookId = getIntent().getStringExtra(EXTRA_NOTEBOOK);
        if (notebookId == null) {
            finish();
            return;
        }
        notebook = app.db.getGroup(notebookId);
        if (notebook == null || !notebook.notebook()) {
            finish();
            return;
        }
        noteId = getIntent().getStringExtra(EXTRA_NOTE);
        // Nová poznámka uložená před obnovou aktivity už má své ID.
        if (savedInstanceState != null && savedInstanceState.getString(STATE_NOTE_ID) != null) {
            noteId = savedInstanceState.getString(STATE_NOTE_ID);
        }
        if (noteId != null) {
            note = app.db.getNote(noteId);
            if (note == null || note.deleted) {
                finish();
                return;
            }
        }
        style = NoteMarkup.style(app.prefs.noteFontSp(), app.prefs.noteHeadingStep(),
                app.prefs.noteHeadingSpace(), app.prefs.noteBlockSpace());
        buildUi();
        if (savedInstanceState != null) restoreDraft(savedInstanceState);
        else cleanupOldDrafts();
        requestMissingAttachments();
    }

    /**
     * Neuložený text přežije obnovu aktivity (změna režimu, systém ukončí
     * aplikaci při výběru obrázku). Text jde do souboru, ne do Bundle –
     * velká poznámka by v Bundle shodila aplikaci (TransactionTooLarge).
     */
    @Override
    protected void onSaveInstanceState(Bundle out) {
        super.onSaveInstanceState(out);
        if (noteId != null) out.putString(STATE_NOTE_ID, noteId);
        out.putInt(STATE_INSERT_AT, insertAt);
        if (!dirty || title == null || body == null) return;
        try {
            File f = new File(draftDir(), notebookId + "-" + (noteId == null ? "new" : noteId) + ".draft");
            String data = title.getText().toString() + "\u0000" + NoteMarkup.serialize(body.getText());
            try (FileOutputStream os = new FileOutputStream(f)) {
                os.write(data.getBytes(StandardCharsets.UTF_8));
            }
            out.putString(STATE_DRAFT, f.getName());
        } catch (Throwable t) {
            LogStore.warn("Note", "koncept nelze uložit", t);
        }
    }

    private File draftDir() {
        File d = new File(getFilesDir(), "note-drafts");
        if (!d.isDirectory()) d.mkdirs();
        return d;
    }

    private void restoreDraft(Bundle state) {
        insertAt = state.getInt(STATE_INSERT_AT, -1);
        String name = state.getString(STATE_DRAFT);
        if (name == null) return;
        File f = new File(draftDir(), new File(name).getName());
        if (!f.isFile()) return;
        try {
            byte[] raw = new byte[(int) Math.min(f.length(), 4_000_000)];
            try (FileInputStream is = new FileInputStream(f)) {
                int off = 0, n;
                while (off < raw.length && (n = is.read(raw, off, raw.length - off)) > 0) off += n;
            }
            String all = new String(raw, StandardCharsets.UTF_8);
            int sep = all.indexOf('\u0000');
            if (sep < 0) return;
            loading = true;
            title.setText(all.substring(0, sep));
            body.setText(NoteMarkup.parse(this, all.substring(sep + 1), style));
            loading = false;
            dirty = true;
            updateBarTitle();
        } catch (Throwable t) {
            LogStore.warn("Note", "koncept nelze obnovit", t);
        } finally {
            loading = false;
            f.delete();
        }
    }

    /** Koncepty, ke kterým se aktivita už nevrátila (zavřená úloha). */
    private void cleanupOldDrafts() {
        File[] files = draftDir().listFiles();
        if (files == null) return;
        long old = System.currentTimeMillis() - 3L * 24 * 3600_000L;
        for (File f : files) if (f.lastModified() < old) f.delete();
    }

    @Override
    protected void onStart() {
        super.onStart();
        Bus.register(this);
    }

    @Override
    protected void onStop() {
        Bus.unregister(this);
        super.onStop();
    }

    @Override
    public void onBus(String event, Object data) {
        if (Bus.TRANSFER.equals(event) && body != null) {
            NoteMarkup.refreshObjectDrawables(this, body.getText());
        } else if (Bus.CONNECTION.equals(event)) {
            requestMissingAttachments();
        }
    }

    protected void onResume() {
        super.onResume();
        if (body != null) {
            NoteMarkup.refreshObjectDrawables(this, body.getText());
            requestMissingAttachments();
        }
    }

    @Override
    public void onBackPressed() {
        closeWithPrompt();
    }

    @Override
    protected void leave(Runnable go) { closeWithPrompt(go); }

    // ------------------------------------------------------------------ UI

    private void buildUi() {
        LinearLayout root = Ui.linear(this, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);

        String startTitle = note != null && note.title != null && !note.title.trim().isEmpty()
                ? note.title : getString(R.string.note_new);
        bar = Ui.appBar(this, R.drawable.ic_back, this::closeWithPrompt, startTitle,
                notebook.name);
        bar.addAction(this, R.drawable.ic_tag, getString(R.string.note_tags), this::editTags);
        bar.addAction(this, R.drawable.ic_attach, getString(R.string.note_all_attachments),
                () -> showObjects(false));
        bar.addAction(this, R.drawable.ic_image, getString(R.string.note_all_images),
                () -> showObjects(true));
        bar.addAction(this, R.drawable.ic_save, getString(R.string.note_save),
                () -> save(false));
        root.addView(bar.root);

        title = new EditText(this);
        title.setHint(R.string.note_title_hint);
        title.setHintTextColor(Ui.TEXT2);
        title.setTextColor(Ui.TEXT);
        title.setTextSize(android.util.TypedValue.COMPLEX_UNIT_SP, style.headingSp(1));
        title.setTypeface(android.graphics.Typeface.DEFAULT_BOLD);
        title.setBackgroundColor(Ui.BG);
        title.setSingleLine(false);
        title.setMaxLines(3);
        title.setInputType(InputType.TYPE_CLASS_TEXT
                | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
                | InputType.TYPE_TEXT_FLAG_MULTI_LINE);
        int tp = Ui.dp(this, 14);
        title.setPadding(tp, Ui.dp(this, 10), tp, Ui.dp(this, 4));
        LinearLayout.LayoutParams titleLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        titleLp.bottomMargin = Ui.dp(this, 10);
        root.addView(title, titleLp);

        root.addView(buildToolbar());

        body = new NoteEditText(this);
        body.setBackgroundColor(Ui.CARD);
        body.setHint(R.string.note_body_hint);
        body.setHintTextColor(Ui.TEXT2);
        body.setTextColor(Ui.TEXT);
        body.setTextSize(android.util.TypedValue.COMPLEX_UNIT_SP, style.fontSp);
        body.setGravity(Gravity.TOP | Gravity.START);
        body.setInputType(InputType.TYPE_CLASS_TEXT
                | InputType.TYPE_TEXT_FLAG_MULTI_LINE
                | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES);
        int bp = Ui.dp(this, 14);
        body.setPadding(bp, Ui.dp(this, 10), bp, Ui.dp(this, 28));
        body.setObjectListener(this::openObjectOptions);
        body.setTaskListener(this::toggleTask);
        root.addView(body, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        setContentView(root);

        loading = true;
        if (note != null) {
            initialTitle = note.title == null ? "" : note.title;
            initialContent = note.content == null ? "" : note.content;
            title.setText(initialTitle);
            body.setText(NoteMarkup.parse(this, initialContent, style));
        }
        loading = false;
        dirty = false;

        TextWatcher watcher = new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int a, int b, int c) {}
            @Override public void onTextChanged(CharSequence s, int a, int b, int c) {}
            @Override public void afterTextChanged(Editable e) {
                if (loading) return;
                dirty = true;
                updateBarTitle();
            }
        };
        title.addTextChangedListener(watcher);
        body.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) {
                pendingPrefixStart = -1;
                if (loading || listUpdate || count != 1 || after != 0 || s.charAt(start) != ' ') return;
                int ls = start;
                while (ls > 0 && s.charAt(ls - 1) != '\n') ls--;
                int le = start;
                while (le < s.length() && s.charAt(le) != '\n') le++;
                int prefix = prefixLength(s.subSequence(ls, le));
                if (prefix > 1 && start == ls + prefix - 1) {
                    pendingPrefixStart = ls;
                    pendingPrefixLength = prefix - 1;
                }
            }
            @Override public void onTextChanged(CharSequence s, int start, int before, int count) {
                if (loading || listUpdate) return;
                // Enter na konci řádku seznamu (i když klávesnice přepíše celé slovo).
                pendingEnter = count == before + 1 && count > 0
                        && s.charAt(start + count - 1) == '\n' ? start + count - 1 : -1;
            }
            @Override public void afterTextChanged(Editable e) {
                if (loading || listUpdate) return;
                dirty = true;
                updateBarTitle();
                if (pendingEnter >= 0) {
                    int nl = pendingEnter;
                    pendingEnter = -1;
                    continueList(e, nl);
                } else if (pendingPrefixStart >= 0) {
                    int ps = pendingPrefixStart, pl = pendingPrefixLength;
                    pendingPrefixStart = -1;
                    if (ps + pl <= e.length()) {
                        listUpdate = true;
                        try {
                            e.delete(ps, ps + pl);
                        } finally {
                            listUpdate = false;
                        }
                    }
                }
                NoteMarkup.refreshTasks(NoteActivity.this, e, style);
                applySpacing(e);
            }
        });
        updateBarTitle();
    }

    private View buildToolbar() {
        HorizontalScrollView scroll = new HorizontalScrollView(this);
        scroll.setHorizontalScrollBarEnabled(false);
        scroll.setBackgroundColor(Ui.CARD);
        LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(Ui.dp(this, 6), Ui.dp(this, 4), Ui.dp(this, 6), Ui.dp(this, 4));

        row.addView(tool("H", true, this::showHeadingDialog));
        row.addView(tool("B", true, () -> toggleStyle(android.graphics.Typeface.BOLD)));
        row.addView(tool("I", false, () -> toggleStyle(android.graphics.Typeface.ITALIC)));
        row.addView(tool("S", false, this::toggleStrike));
        row.addView(Ui.iconButton(this, R.drawable.ic_list_bullet, getString(R.string.note_bullets),
                Ui.TEXT, 40, v -> applyList(LIST_BULLET)));
        row.addView(Ui.iconButton(this, R.drawable.ic_list_number, getString(R.string.note_numbers),
                Ui.TEXT, 40, v -> applyList(LIST_NUMBER)));
        row.addView(Ui.iconButton(this, R.drawable.ic_list_check, getString(R.string.note_tasks),
                Ui.TEXT, 40, v -> applyList(LIST_TASK)));
        row.addView(Ui.iconButton(this, R.drawable.ic_image, getString(R.string.note_insert_image),
                Ui.TEXT, 40, v -> pickFile(true)));
        row.addView(Ui.iconButton(this, R.drawable.ic_attach,
                getString(R.string.note_insert_attachment), Ui.TEXT, 40, v -> pickFile(false)));
        scroll.addView(row);
        LinearLayout wrap = Ui.linear(this, LinearLayout.VERTICAL);
        wrap.addView(Ui.divider(this, Ui.DIVIDER, 1));
        wrap.addView(scroll);
        wrap.addView(Ui.divider(this, Ui.DIVIDER, 1));
        return wrap;
    }

    private TextView tool(String label, boolean bold, Runnable action) {
        TextView t = Ui.text(this, label, 15, Ui.TEXT, bold);
        t.setGravity(Gravity.CENTER);
        t.setMinWidth(Ui.dp(this, 38));
        t.setPadding(Ui.dp(this, 10), Ui.dp(this, 9), Ui.dp(this, 10), Ui.dp(this, 9));
        t.setBackground(Ui.selectable(this));
        t.setOnClickListener(v -> action.run());
        return t;
    }

    private void updateBarTitle() {
        String t = title == null ? "" : title.getText().toString().trim();
        if (t.isEmpty()) t = getString(R.string.note_untitled);
        bar.setTitle(t, notebook.name);
    }

    // ------------------------------------------------------------------ ukládání

    private void save(boolean finishAfter) {
        String t = title.getText().toString().trim();
        String content = NoteMarkup.serialize(body.getText());
        try {
            Note saved = app.engine.saveNote(noteId, notebookId, t, content);
            noteId = saved.id;
            note = saved;
            if (pendingTags != null) {
                app.db.setNoteTags(noteId, pendingTags);
                pendingTags = null;
            }
            initialTitle = t;
            initialContent = content;
            dirty = false;
            updateBarTitle();
            Ui.toast(this, getString(R.string.note_saved));
            if (finishAfter) finish();
        } catch (Throwable e) {
            Ui.toast(this, e.getMessage() == null ? getString(R.string.error) : e.getMessage());
        }
    }

    private void closeWithPrompt() { closeWithPrompt(null); }

    /** go = kam pokračovat místo pouhého zavření. */
    private void closeWithPrompt(Runnable go) {
        if (dirty && title.getText().toString().trim().equals(initialTitle.trim())
                && NoteMarkup.serialize(body.getText()).equals(initialContent)) {
            dirty = false; // změněno a vráceno zpět – není co ukládat
        }
        Runnable end = go == null ? this::finish : go;
        if (!dirty) {
            end.run();
            return;
        }
        new Dialogs.Builder(this)
                .setTitle(R.string.note_unsaved_title)
                .setMessage(R.string.note_unsaved_q)
                .setPositiveButton(R.string.save, (d, w) -> {
                    save(false);
                    if (!dirty) end.run();
                })
                .setNegativeButton(R.string.note_discard, (d, w) -> end.run())
                .setNeutralButton(R.string.cancel, null)
                .show();
    }

    /** Mezery pod odstavci se musí dorovnat i u právě psaného textu. */
    private void applySpacing(Editable text) {
        if (spacingUpdate || text == null) return;
        spacingUpdate = true;
        try {
            NoteMarkup.refreshBlockSpacing(text, style);
        } finally {
            spacingUpdate = false;
        }
    }

    // ------------------------------------------------------------------ formátování

    private void showHeadingDialog() {
        String[] items = {getString(R.string.note_text), getString(R.string.note_heading_1),
                getString(R.string.note_heading_2), getString(R.string.note_heading_3),
                getString(R.string.note_heading_4)};
        int current = NoteMarkup.headingLevelAt(body.getText(), body.getSelectionStart());
        new Dialogs.Builder(this)
                .setTitle(R.string.note_heading)
                .setSingleChoiceItems(items, current, (d, which) -> {
                    d.dismiss();
                    int s = Math.min(body.getSelectionStart(), body.getSelectionEnd());
                    int e = Math.max(body.getSelectionStart(), body.getSelectionEnd());
                    NoteMarkup.toggleHeading(body.getText(), which, s, e, style);
                    applySpacing(body.getText());
                    dirty = true;
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private void toggleStyle(int flag) {
        int s = Math.min(body.getSelectionStart(), body.getSelectionEnd());
        int e = Math.max(body.getSelectionStart(), body.getSelectionEnd());
        if (s == e) {
            Ui.toast(this, getString(R.string.note_select_text));
            return;
        }
        Editable ed = body.getText();
        int combined = 0;
        for (StyleSpan sp : ed.getSpans(s, e, StyleSpan.class)) {
            if (ed.getSpanStart(sp) <= s && ed.getSpanEnd(sp) >= e) {
                combined |= sp.getStyle();
            }
        }
        List<StyleSpan> inside = new ArrayList<>();
        for (StyleSpan sp : ed.getSpans(s, e, StyleSpan.class)) {
            if (ed.getSpanStart(sp) >= s && ed.getSpanEnd(sp) <= e) inside.add(sp);
        }
        for (StyleSpan sp : inside) ed.removeSpan(sp);
        if ((combined & flag) != 0) combined &= ~flag;
        else combined |= flag;
        if (combined != 0) {
            // Styly ukládáme po řádcích, aby přežily serializaci značek.
            int pos = s;
            while (pos < e) {
                int nl = ed.toString().indexOf('\n', pos);
                int end = nl < 0 || nl > e ? e : nl;
                pos = skipTaskMark(ed, pos);
                if (end > pos) {
                    ed.setSpan(new StyleSpan(combined), pos, end,
                            Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                }
                if (nl < 0 || nl >= e) break;
                pos = nl + 1;
            }
        }
        dirty = true;
    }

    private void toggleStrike() {
        int s = Math.min(body.getSelectionStart(), body.getSelectionEnd());
        int e = Math.max(body.getSelectionStart(), body.getSelectionEnd());
        if (s == e) {
            Ui.toast(this, getString(R.string.note_select_text));
            return;
        }
        Editable ed = body.getText();
        android.text.style.StrikethroughSpan[] spans =
                ed.getSpans(s, e, android.text.style.StrikethroughSpan.class);
        if (spans.length > 0) {
            for (android.text.style.StrikethroughSpan sp : spans) ed.removeSpan(sp);
        } else {
            int pos = s;
            while (pos < e) {
                int nl = ed.toString().indexOf('\n', pos);
                int end = nl < 0 || nl > e ? e : nl;
                pos = skipTaskMark(ed, pos);
                if (end > pos) {
                    ed.setSpan(new android.text.style.StrikethroughSpan(), pos, end,
                            Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                }
                if (nl < 0 || nl >= e) break;
                pos = nl + 1;
            }
        }
        dirty = true;
    }

    /** Na začátku řádku stojí značka úkolu → styl začne až za ní. */
    private static int skipTaskMark(CharSequence text, int pos) {
        int ls = pos;
        while (ls > 0 && text.charAt(ls - 1) != '\n') ls--;
        return NoteMarkup.isTaskStart(text, ls) && pos < ls + 2 ? ls + 2 : pos;
    }

    private static final java.util.regex.Pattern NUMBER_PREFIX =
            java.util.regex.Pattern.compile("^(\\d{1,4})\\. ");

    /** Druh seznamu na začátku řádku (0 = žádný). */
    private static int listType(CharSequence line) {
        if (line.length() >= 2 && line.charAt(1) == ' ') {
            char c = line.charAt(0);
            if (c == '•') return LIST_BULLET;
            if (c == NoteMarkup.TASK_OPEN || c == NoteMarkup.TASK_DONE) return LIST_TASK;
        }
        return NUMBER_PREFIX.matcher(line).find() ? LIST_NUMBER : 0;
    }

    private static int prefixLength(CharSequence line) {
        int type = listType(line);
        if (type == LIST_BULLET || type == LIST_TASK) return 2;
        if (type == LIST_NUMBER) {
            java.util.regex.Matcher m = NUMBER_PREFIX.matcher(line);
            if (m.find()) return m.end();
        }
        return 0;
    }

    /**
     * Odrážky, číslování nebo úkoly na řádcích výběru – co řádek, to položka.
     * Když už všechny vybrané řádky daný druh mají, značky se odeberou.
     * Mění se jen značky na začátku řádků, formátování textu zůstává.
     */
    private void applyList(int type) {
        Editable ed = body.getText();
        int s = Math.min(body.getSelectionStart(), body.getSelectionEnd());
        int e = Math.max(body.getSelectionStart(), body.getSelectionEnd());
        if (s < 0) s = e = ed.length();
        int lineStart = s;
        while (lineStart > 0 && ed.charAt(lineStart - 1) != '\n') lineStart--;
        int lineEnd = e;
        while (lineEnd < ed.length() && ed.charAt(lineEnd) != '\n') lineEnd++;
        List<int[]> lines = new ArrayList<>();
        int pos = lineStart;
        while (true) {
            int nl = ed.toString().indexOf('\n', pos);
            int end = nl < 0 || nl > lineEnd ? lineEnd : nl;
            lines.add(new int[]{pos, end});
            if (end >= lineEnd) break;
            pos = end + 1;
        }
        boolean single = lines.size() == 1;
        boolean all = true, any = false;
        for (int[] l : lines) {
            CharSequence line = ed.subSequence(l[0], l[1]);
            if (line.length() == 0) continue;
            any = true;
            if (listType(line) != type) all = false;
        }
        boolean remove = any && all;
        int[] numbers = new int[lines.size()];
        int n = 0;
        for (int i = 0; i < lines.size(); i++) {
            if (single || lines.get(i)[1] > lines.get(i)[0]) numbers[i] = ++n;
        }
        listUpdate = true;
        try {
            for (int i = lines.size() - 1; i >= 0; i--) {
                int[] l = lines.get(i);
                CharSequence line = ed.subSequence(l[0], l[1]);
                if (line.length() == 0 && !single) continue;
                int old = prefixLength(line);
                String add;
                if (remove) add = "";
                else if (type == LIST_BULLET) add = "• ";
                else if (type == LIST_NUMBER) add = numbers[i] + ". ";
                else add = listType(line) == LIST_TASK ? line.subSequence(0, 2).toString()
                            : NoteMarkup.TASK_OPEN + " ";
                ed.replace(l[0], l[0] + old, add);
            }
        } finally {
            listUpdate = false;
        }
        NoteMarkup.refreshTasks(this, ed, style);
        applySpacing(ed);
        dirty = true;
        updateBarTitle();
    }

    /**
     * Enter na řádku seznamu založí další položku; Enter na prázdné položce
     * seznam ukončí (značka zmizí a nový řádek se nepřidá).
     */
    private void continueList(Editable ed, int nl) {
        if (nl < 0 || nl >= ed.length() || ed.charAt(nl) != '\n') return;
        int ls = nl;
        while (ls > 0 && ed.charAt(ls - 1) != '\n') ls--;
        CharSequence line = ed.subSequence(ls, nl);
        int type = listType(line);
        if (type == 0) return;
        int prefix = prefixLength(line);
        listUpdate = true;
        try {
            if (line.length() <= prefix) {
                ed.delete(ls, nl + 1);
            } else {
                String next;
                if (type == LIST_BULLET) next = "• ";
                else if (type == LIST_TASK) next = NoteMarkup.TASK_OPEN + " ";
                else {
                    java.util.regex.Matcher m = NUMBER_PREFIX.matcher(line);
                    next = (m.find() ? Integer.parseInt(m.group(1)) + 1 : 1) + ". ";
                }
                ed.insert(nl + 1, next);
            }
        } finally {
            listUpdate = false;
        }
    }

    /** Klepnutí na políčko: splněno ↔ nesplněno, úkol zůstává na svém místě. */
    private void toggleTask(int pos) {
        Editable ed = body.getText();
        if (!NoteMarkup.isTaskStart(ed, pos)) return;
        boolean done = ed.charAt(pos) == NoteMarkup.TASK_DONE;
        int ss = body.getSelectionStart(), se = body.getSelectionEnd();
        int sy = body.getScrollY();
        listUpdate = true;
        try {
            ed.replace(pos, pos + 1, String.valueOf(done ? NoteMarkup.TASK_OPEN : NoteMarkup.TASK_DONE));
        } finally {
            listUpdate = false;
        }
        NoteMarkup.refreshTasks(this, ed, style);
        applySpacing(ed);
        // Přeškrtnutí je jen vzhled (bez změny rozvržení) a EditText ho v uložených
        // vykresleních bloků textu nepřekreslí, dokud se nezmění text → nové rozvržení.
        loading = true;
        try {
            body.setText(ed);
        } finally {
            loading = false;
        }
        int len = body.length();
        if (ss >= 0 && se >= 0) body.setSelection(Math.min(ss, len), Math.min(se, len));
        body.post(() -> body.scrollTo(body.getScrollX(), sy));
        dirty = true;
        updateBarTitle();
    }

    // ------------------------------------------------------------------ štítky

    private void editTags() {
        List<String> current = noteId != null ? app.db.getNoteTags(noteId)
                : (pendingTags != null ? pendingTags : new ArrayList<>());
        Dialogs.prompt(this, getString(R.string.note_tags), getString(R.string.note_tags_hint),
                android.text.TextUtils.join(", ", current), false, false, text -> {
                    List<String> parsed = new ArrayList<>();
                    if (text != null) {
                        for (String part : text.split(",")) {
                            String tag = part.trim();
                            if (!tag.isEmpty() && !parsed.contains(tag)) parsed.add(tag);
                        }
                    }
                    if (noteId != null) {
                        app.db.setNoteTags(noteId, parsed);
                        Bus.post(Bus.REFRESH, null);
                    } else {
                        pendingTags = parsed;
                    }
                    Ui.toast(this, getString(R.string.tags_saved));
                });
    }

    // ------------------------------------------------------------------ objekty

    private void pickFile(boolean image) {
        insertAt = body.getSelectionStart();
        Intent i = new Intent(Intent.ACTION_GET_CONTENT);
        i.addCategory(Intent.CATEGORY_OPENABLE);
        i.setType(image ? "image/*" : "*/*");
        try {
            startActivityForResult(Intent.createChooser(i, getString(image
                    ? R.string.note_insert_image : R.string.note_insert_attachment)),
                    image ? REQ_IMAGE : REQ_FILE);
        } catch (Throwable t) {
            Ui.toast(this, getString(R.string.no_app_for_file));
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (resultCode != RESULT_OK || data == null) return;
        if (requestCode != REQ_IMAGE && requestCode != REQ_FILE) return;
        Uri uri = data.getData();
        if (uri == null) return;
        final boolean image = requestCode == REQ_IMAGE;
        prepareAttachment(uri, image, false);
    }

    private void prepareAttachment(Uri uri, boolean image, boolean force) {
        Ui.toast(this, getString(R.string.loading));
        new Thread(() -> {
            try {
                PreparedAttachment p = AttachmentStore.prepare(this, uri, force);
                if (image && !AttachmentStore.isImage(p.mime, p.name)) {
                    throw new AttachmentStore.UnsupportedImageException();
                }
                String id = app.engine.storeNoteAttachment(p);
                runOnUiThread(() -> insertObject(id, p.name, p.mime, p.size));
            } catch (AttachmentStore.TooLargeException e) {
                runOnUiThread(() -> {
                    if (e.canOverride()) {
                        Dialogs.confirm(this, getString(R.string.attachment_over_limit_title),
                                getString(R.string.attachment_over_limit_q,
                                        AttachmentStore.humanSize(e.size),
                                        AttachmentStore.humanSize(e.limit)),
                                getString(R.string.insert_anyway),
                                () -> prepareAttachment(uri, image, true));
                    } else {
                        Ui.toast(this, getString(R.string.attachment_too_large));
                    }
                });
            } catch (AttachmentStore.UnsupportedImageException e) {
                runOnUiThread(() -> Ui.toast(this, getString(R.string.attachment_unsupported)));
            } catch (Throwable e) {
                runOnUiThread(() -> Ui.toast(this, getString(R.string.attachment_compress_failed)));
            }
        }, "vatra-note-attach").start();
    }

    private void insertObject(String attachmentId, String name, String mime, long size) {
        Editable ed = body.getText();
        int at = insertAt < 0 ? body.getSelectionStart() : insertAt;
        at = Math.max(0, Math.min(at, ed.length()));
        NoteMarkup.ObjectData data = new NoteMarkup.ObjectData(attachmentId, name, mime, size);
        NoteMarkup.NoteObject span = NoteMarkup.newObjectSpan(this, data);
        ed.insert(at, "\uFFFC");
        ed.setSpan(span, at, at + 1, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
        body.setSelection(at + 1);
        dirty = true;
        insertAt = -1;
    }

    private void openObjectOptions(NoteMarkup.NoteObject obj) {
        // Ťuknutí na stažený obrázek ho rovnou otevře v prohlížeči.
        if (obj != null && obj.image()
                && com.otutom.notes.media.AttachmentStore.exists(this, obj.attachmentId())) {
            NoteMarkup.openObject(this, obj, notebookId, body.getText());
            return;
        }
        String[] items = {getString(R.string.note_object_open),
                getString(R.string.note_object_delete)};
        new Dialogs.Builder(this)
                .setTitle(R.string.note_object_options)
                .setItems(items, (d, which) -> {
                    if (which == 0) {
                        NoteMarkup.openObject(this, obj, notebookId, body.getText());
                    } else {
                        Dialogs.confirm(this, getString(R.string.note_object_delete),
                                getString(R.string.note_object_delete_q),
                                getString(R.string.delete), () -> {
                                    NoteMarkup.deleteObject(body.getText(), obj);
                                    dirty = true;
                                });
                    }
                })
                .show();
    }

    private void showObjects(boolean imagesOnly) {
        final List<NoteMarkup.ObjectData> objects =
                NoteMarkup.objectsIn(NoteMarkup.serialize(body.getText()));
        final List<NoteMarkup.ObjectData> filtered = new ArrayList<>();
        for (NoteMarkup.ObjectData o : objects) {
            if (!imagesOnly || o.image()) filtered.add(o);
        }
        if (filtered.isEmpty()) {
            Ui.toast(this, getString(imagesOnly
                    ? R.string.note_images_empty : R.string.note_attachments_empty));
            return;
        }
        String[] items = new String[filtered.size()];
        for (int i = 0; i < filtered.size(); i++) {
            NoteMarkup.ObjectData o = filtered.get(i);
            items[i] = o.name + " · " + AttachmentStore.humanSize(o.size);
        }
        new Dialogs.Builder(this)
                .setTitle(imagesOnly ? R.string.note_all_images : R.string.note_all_attachments)
                .setItems(items, (d, which) -> {
                    NoteMarkup.ObjectData o = filtered.get(which);
                    NoteMarkup.NoteObject span = NoteMarkup.findObjectByAttachment(
                            body.getText(), o.id);
                    if (span != null) NoteMarkup.openObject(this, span, notebookId, body.getText());
                })
                .setNegativeButton(R.string.close, null)
                .show();
    }

    private void requestMissingAttachments() {
        for (NoteMarkup.ObjectData o : NoteMarkup.objectsIn(initialContent)) {
            if (!AttachmentStore.exists(this, o.id)) {
                app.engine.requestNoteAttachment(o.id, notebookId);
            }
        }
    }
}
