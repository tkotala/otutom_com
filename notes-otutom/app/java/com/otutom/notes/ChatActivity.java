package com.otutom.notes;

import android.app.Activity;
import android.content.Intent;
import android.content.res.ColorStateList;
import android.graphics.Bitmap;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.text.TextUtils;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.inputmethod.InputMethodManager;
import android.widget.BaseAdapter;
import android.widget.Button;
import android.widget.EditText;
import android.widget.HorizontalScrollView;
import android.widget.ImageButton;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.ProgressBar;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import com.otutom.notes.core.MessageImport;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Member;
import com.otutom.notes.data.Message;
import com.otutom.notes.media.AttachmentStore;
import com.otutom.notes.media.PreparedAttachment;
import com.otutom.notes.net.Engine;
import com.otutom.notes.net.NetInfo;
import com.otutom.notes.service.Notifier;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.Ui;

/** Chat 1:1 i skupinové fórum – zprávy, přílohy, odpovědi, štítky a kopírování. */
public final class ChatActivity extends BaseActivity implements Bus.Listener {
    public static final String EXTRA_PEER = "peer";
    public static final String EXTRA_GROUP = "group";
    public static final String EXTRA_SCROLL = "scroll";

    private static final int REQ_PICK = 2001;
    private static final int REQ_IMPORT = 2002;

    private App app;
    private Prefs prefs;
    private Engine engine;
    private boolean group;
    private String convId;
    private String convKey;
    private Contact contact;
    private Group groupObj;

    private Ui.AppBar bar;
    private ListView list;
    private MessageAdapter adapter;
    private final List<Message> messages = new ArrayList<>();
    private final Map<String, Message> byId = new HashMap<>();
    private Map<String, List<String>> tagMap = new HashMap<>();

    private EditText input;
    private LinearLayout replyBar;
    private TextView replyLabel;
    private LinearLayout inviteBar;
    private TextView inviteLabel;
    private LinearLayout attachBar;
    private TextView attachLabel;
    private String replyTo;
    private PreparedAttachment pendingAttachment;
    private boolean preparing;
    private String scrollTo;
    /** Zpráva, kolem které je chat otevřený (skok z hledání). */
    private String anchorId;
    private String lastRevision;
    /** Zpráva, ke které je právě otevřené kontextové menu – v chatu se zvýrazní. */
    private String menuMessageId;
    /** Hromadný výběr zpráv (mazání více najednou). */
    private boolean selecting;
    private final java.util.LinkedHashMap<String, Message> selected = new java.util.LinkedHashMap<>();
    private LinearLayout selectBar;
    private TextView selectLabel;
    private View composerView;

    // Dlouhá historie: chat drží jen okno zpráv a další stránky načítá při
    // rolování (nahoru starší, v okně ze starší historie dolů novější).
    private static final int PAGE = 150;
    private static final int MAX_WINDOW = 1200;
    /** Okno sahá až k nejnovější zprávě. */
    private boolean atNewest = true;
    /** Před prvním načteným jsou ještě starší zprávy. */
    private boolean hasOlder = true;
    private boolean paging;
    private boolean userScrolled;
    /** Rozepsané zprávy podle konverzace, do ukončení aplikace. */
    private static final java.util.Map<String, String> DRAFTS = new java.util.HashMap<>();
    /** Chat drží u nejnovější zprávy, dokud uživatel neodroluje nahoru nebo neskočí na jinou zprávu. */
    private boolean stick = true;
    private ImageButton jumpNewest;
    /** Citované zprávy mimo načtené okno. */
    private final Map<String, Message> quoteCache = new HashMap<>();

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        app = App.get(this);
        prefs = app.prefs;
        engine = app.engine;
        Intent it = getIntent();
        group = it.hasExtra(EXTRA_GROUP);
        convId = group ? it.getStringExtra(EXTRA_GROUP) : it.getStringExtra(EXTRA_PEER);
        scrollTo = it.getStringExtra(EXTRA_SCROLL);
        anchorId = scrollTo;
        if (convId == null) {
            finish();
            return;
        }
        if (group) {
            groupObj = app.db.getGroup(convId);
            if (groupObj == null) {
                finish();
                return;
            }
            convKey = "g:" + convId;
        } else {
            contact = app.db.getContact(convId);
            if (contact == null) {
                finish();
                return;
            }
            convKey = "c:" + convId;
        }
        buildUi();
        reload(false);
        updateSubtitle();
    }

    @Override
    protected void onStart() {
        super.onStart();
        Bus.register(this);
        Bus.activityStarted();
        Bus.setOpenConversation(convKey);
        app.db.markConversationRead(group, convId);
        Notifier.cancel(this, convKey);
    }

    @Override
    protected void onStop() {
        if (input != null) DRAFTS.put(convId, input.getText().toString());
        Bus.unregister(this);
        Bus.clearOpenConversation(convKey);
        Bus.activityStopped();
        super.onStop();
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (!group) engine.ensureConnected(convId);
        updateSubtitle();
    }

    @Override
    public void onBackPressed() {
        if (selecting) {
            exitSelection();
        } else if (replyBar != null && replyBar.getVisibility() == View.VISIBLE) {
            cancelReply();
        } else if (pendingAttachment != null) {
            clearAttachment();
        } else {
            super.onBackPressed();
        }
    }

    // ------------------------------------------------------------------ UI

    private void buildUi() {
        LinearLayout root = Ui.linear(this, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);

        bar = Ui.appBar(this, R.drawable.ic_back, this::finish,
                group ? groupObj.name : contact.name, null);
        if (group) {
            bar.addAction(this, R.drawable.ic_tag, getString(R.string.tags), this::openTags);
            bar.addAction(this, R.drawable.ic_search, getString(R.string.search_in_group), this::openSearch);
            bar.addAction(this, R.drawable.ic_more, getString(R.string.group_menu), this::groupMenu);
        } else {
            bar.addAction(this, R.drawable.ic_tag, getString(R.string.tags), this::openTags);
            bar.addAction(this, R.drawable.ic_search, getString(R.string.search_in_chat), this::openSearch);
            bar.addAction(this, R.drawable.ic_more, getString(R.string.chat_menu), this::chatMenu);
        }
        root.addView(bar.root);

        // Odkaz na zprávu, na kterou právě odpovídáme – hned nahoře.
        replyBar = Ui.linear(this, LinearLayout.HORIZONTAL);
        replyBar.setBackgroundColor(Ui.REPLY_BG);
        replyBar.setGravity(Gravity.CENTER_VERTICAL);
        replyBar.setPadding(Ui.dp(this, 1), 0, Ui.dp(this, 4), 0);
        replyBar.setVisibility(View.GONE);
        replyBar.addView(Ui.iconButton(this, R.drawable.ic_reply,
                getString(R.string.reply), Ui.GREEN_DARK, 36, v -> scrollToReply()));
        replyLabel = Ui.text(this, "", 13, Ui.GREEN_DARK, false);
        replyLabel.setSingleLine(true);
        replyLabel.setEllipsize(TextUtils.TruncateAt.END);
        replyLabel.setPadding(Ui.dp(this, 2), Ui.dp(this, 8), Ui.dp(this, 4), Ui.dp(this, 8));
        replyLabel.setBackground(Ui.selectableRow(this));
        replyLabel.setOnClickListener(v -> scrollToReply());
        replyBar.addView(replyLabel, new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        replyBar.addView(Ui.iconButton(this, R.drawable.ic_close,
                getString(R.string.cancel_reply), Ui.TEXT2, 36, v -> cancelReply()));
        root.addView(replyBar);

        // Odeslané pozvánky do skupiny – ať je hned vidět, na koho se čeká.
        inviteBar = Ui.linear(this, LinearLayout.HORIZONTAL);
        inviteBar.setBackgroundColor(Ui.GREEN_LIGHT);
        inviteBar.setGravity(Gravity.CENTER_VERTICAL);
        inviteBar.setPadding(Ui.dp(this, 12), 0, Ui.dp(this, 6), 0);
        inviteBar.setVisibility(View.GONE);
        inviteBar.addView(Ui.iconButton(this, R.drawable.ic_group_add,
                getString(R.string.group_members_and_invites), Ui.GREEN_DARK, 36,
                v -> showMembers()));
        inviteLabel = Ui.text(this, "", 12, Ui.GREEN_DARK, false);
        inviteLabel.setLineSpacing(Ui.dp(this, 1), 1f);
        inviteLabel.setPadding(0, Ui.dp(this, 8), Ui.dp(this, 4), Ui.dp(this, 8));
        inviteLabel.setBackground(Ui.selectableRow(this));
        inviteLabel.setOnClickListener(v -> showMembers());
        inviteBar.addView(inviteLabel, new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        root.addView(inviteBar);


        list = new ListView(this);
        list.setBackgroundColor(Ui.BG);
        list.setDivider(null);
        list.setDividerHeight(0);
        list.setClipToPadding(false);
        list.setPadding(0, Ui.dp(this, 6), 0, Ui.dp(this, 6));
        list.setVerticalScrollBarEnabled(true);
        adapter = new MessageAdapter();
        list.setAdapter(adapter);
        list.setOnScrollListener(new android.widget.AbsListView.OnScrollListener() {
            @Override
            public void onScrollStateChanged(android.widget.AbsListView v, int state) {
                if (state != SCROLL_STATE_IDLE) userScrolled = true;
                moving = state != SCROLL_STATE_IDLE;
                stick = atEnd();
            }

            private boolean moving;

            @Override
            public void onScroll(android.widget.AbsListView v, int first, int visible, int total) {
                updateJumpButton(first, visible, total);
                if (moving) stick = atEnd();
                if (!userScrolled || paging || total == 0 || messages.isEmpty()) return;
                if (first == 0 && hasOlder) {
                    list.post(ChatActivity.this::loadOlder);
                } else if (!atNewest && first + visible >= total) {
                    list.post(ChatActivity.this::loadNewer);
                }
            }
        });
        list.setOnItemLongClickListener((parent, view, position, id) -> {
            if (position >= 0 && position < messages.size()) {
                if (selecting) toggleSelected(messages.get(position));
                else messageMenu(messages.get(position));
            }
            return true;
        });
        // Klávesnice nebo lišta zmenší seznam: nejnovější zpráva zůstane vidět.
        list.addOnLayoutChangeListener((v, l, t, r, b, ol, ot, or, ob) -> {
            if (b - t != ob - ot && stick) list.post(this::toEnd);
        });
        // Seznam s plovoucím tlačítkem „↓ na nejnovější“ (při čtení starší historie).
        android.widget.FrameLayout listBox = new android.widget.FrameLayout(this);
        listBox.addView(list, new android.widget.FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        jumpNewest = new ImageButton(this);
        jumpNewest.setImageResource(R.drawable.ic_chevron);
        jumpNewest.setRotation(90f); // šipka doprava → dolů
        jumpNewest.setColorFilter(0xFFFFFFFF);
        jumpNewest.setContentDescription(getString(R.string.jump_to_newest));
        // pevná tmavá zelená: bílá šipka je čitelná ve světlém i tmavém režimu
        jumpNewest.setBackground(Ui.round(Ui.GREEN, Ui.dp(this, 22)));
        jumpNewest.setElevation(Ui.dp(this, 4));
        int jp = Ui.dp(this, 10);
        jumpNewest.setPadding(jp, jp, jp, jp);
        jumpNewest.setScaleType(ImageView.ScaleType.FIT_CENTER);
        jumpNewest.setVisibility(View.GONE);
        jumpNewest.setOnClickListener(v -> jumpToNewest());
        android.widget.FrameLayout.LayoutParams jlp = new android.widget.FrameLayout.LayoutParams(
                Ui.dp(this, 44), Ui.dp(this, 44), Gravity.BOTTOM | Gravity.END);
        jlp.setMargins(0, 0, Ui.dp(this, 14), Ui.dp(this, 14));
        listBox.addView(jumpNewest, jlp);
        root.addView(listBox, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        attachBar = Ui.linear(this, LinearLayout.HORIZONTAL);
        attachBar.setBackgroundColor(Ui.INPUT_BG);
        attachBar.setGravity(Gravity.CENTER_VERTICAL);
        attachBar.setPadding(Ui.dp(this, 12), Ui.dp(this, 4), Ui.dp(this, 4), Ui.dp(this, 4));
        attachBar.setVisibility(View.GONE);
        ImageView fileIcon = new ImageView(this);
        fileIcon.setImageResource(R.drawable.ic_file);
        fileIcon.setColorFilter(Ui.TEXT2);
        attachBar.addView(fileIcon, new LinearLayout.LayoutParams(
                Ui.dp(this, 20), Ui.dp(this, 20)));
        attachLabel = Ui.text(this, "", 13, Ui.TEXT, false);
        attachLabel.setSingleLine(true);
        attachLabel.setEllipsize(TextUtils.TruncateAt.END);
        LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        alp.leftMargin = Ui.dp(this, 8);
        attachBar.addView(attachLabel, alp);
        attachBar.addView(Ui.iconButton(this, R.drawable.ic_close,
                getString(R.string.cancel), Ui.TEXT2, 36, v -> clearAttachment()));
        root.addView(attachBar);

        selectBar = Ui.linear(this, LinearLayout.HORIZONTAL);
        selectBar.setBackgroundColor(Ui.CARD);
        selectBar.setGravity(Gravity.CENTER_VERTICAL);
        selectBar.setPadding(Ui.dp(this, 4), Ui.dp(this, 4), Ui.dp(this, 6), Ui.dp(this, 4));
        selectBar.setVisibility(View.GONE);
        selectBar.addView(Ui.iconButton(this, R.drawable.ic_close, getString(R.string.cancel),
                Ui.TEXT2, 44, v -> exitSelection()));
        selectLabel = Ui.text(this, "", 16, Ui.TEXT, true);
        LinearLayout.LayoutParams slp2 = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        slp2.leftMargin = Ui.dp(this, 6);
        selectBar.addView(selectLabel, slp2);
        selectBar.addView(Ui.iconButton(this, R.drawable.ic_trash, getString(R.string.delete_selected),
                Ui.DANGER, 44, v -> deleteSelected()));
        root.addView(selectBar);

        LinearLayout composer = Ui.linear(this, LinearLayout.HORIZONTAL);
        composerView = composer;
        composer.setBackgroundColor(Ui.CARD);
        composer.setGravity(Gravity.BOTTOM);
        composer.setPadding(Ui.dp(this, 6), Ui.dp(this, 6), Ui.dp(this, 6), Ui.dp(this, 6));
        ImageButton attach = Ui.iconButton(this, R.drawable.ic_attach,
                getString(R.string.attach), Ui.TEXT2, 44, v -> pickAttachment());
        composer.addView(attach);
        input = Ui.input(this, group ? getString(R.string.new_post) : getString(R.string.new_message),
                android.text.InputType.TYPE_CLASS_TEXT | android.text.InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
                        | android.text.InputType.TYPE_TEXT_FLAG_MULTI_LINE);
        input.setBackground(Ui.rounded(this, Ui.INPUT_BG, 0, 22, 0));
        input.setPadding(Ui.dp(this, 14), Ui.dp(this, 10), Ui.dp(this, 14), Ui.dp(this, 10));
        input.setMaxLines(5);
        input.setSingleLine(false);
        String draft = DRAFTS.get(convId);
        if (draft != null) input.append(draft);
        LinearLayout.LayoutParams ilp = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        ilp.leftMargin = Ui.dp(this, 4);
        ilp.rightMargin = Ui.dp(this, 6);
        composer.addView(input, ilp);
        ImageButton send = Ui.iconButton(this, R.drawable.ic_send,
                getString(R.string.post), Ui.WHITE, 46, v -> send());
        GradientDrawable sendBg = new GradientDrawable();
        sendBg.setShape(GradientDrawable.OVAL);
        sendBg.setColor(Ui.GREEN);
        send.setBackground(sendBg);
        composer.addView(send);
        root.addView(composer);
        if (!group && contact != null && contact.removed()) {
            // Druhé zařízení mě odebralo: historie zůstává, psát nejde.
            composer.setVisibility(View.GONE);
            LinearLayout gone = Ui.linear(this, LinearLayout.VERTICAL);
            gone.setBackgroundColor(Ui.CARD);
            gone.setPadding(Ui.dp(this, 16), Ui.dp(this, 12), Ui.dp(this, 16), Ui.dp(this, 12));
            gone.addView(Ui.text(this, getString(R.string.device_removed_chat), 16, Ui.DANGER, true));
            Button again = Ui.button(this, getString(R.string.pair_again_device), true);
            again.setOnClickListener(v -> startActivity(new Intent(this, AddContactActivity.class)));
            LinearLayout.LayoutParams glp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            glp.topMargin = Ui.dp(this, 8);
            gone.addView(again, glp);
            root.addView(gone);
        }
        setContentView(root);
    }

    private void updateSubtitle() {
        updateInviteBar();
        if (bar == null) return;
        if (group) {
            Group fresh = app.db.getGroup(convId); // název se mohl změnit (přejmenování)
            if (fresh != null) groupObj = fresh;
            List<Member> members = app.db.getActiveMembers(convId);
            int online = 0;
            for (Member m : members) if (engine.isOnline(m.peerId)) online++;
            bar.setTitle(groupObj.name, getString(R.string.members_online, online, members.size()));
        } else {
            boolean on = engine.isOnline(convId);
            String sub = contact != null && contact.removed() ? getString(R.string.device_removed_pill)
                    : on ? getString(R.string.online) : getString(R.string.offline);
            String t = null;
            if (on) {
                com.otutom.notes.net.Connection c = engine.connection(convId);
                if (c != null && c.transport != null) t = transportLabel(c.transport);
            }
            bar.setTitle(contact.name, t == null ? sub : sub + " · " + t);
        }
    }

    /** Ukáže odeslané pozvánky do skupiny, na které se ještě čeká. */
    private void updateInviteBar() {
        if (!group || inviteBar == null) return;
        List<String> waiting = new ArrayList<>();
        for (Member m : app.db.getActiveMembers(convId)) {
            if (m.status == Protocol.MEMBER_INVITED) {
                waiting.add(m.name == null || m.name.isEmpty() ? NetInfo.shortId(m.peerId) : m.name);
            }
        }
        if (waiting.isEmpty()) {
            inviteBar.setVisibility(View.GONE);
            return;
        }
        inviteLabel.setText(getString(R.string.group_invited_count, waiting.size())
                + " · " + TextUtils.join(", ", waiting)
                + "\n" + getString(R.string.group_invite_note));
        inviteBar.setVisibility(View.VISIBLE);
    }

    /** Pozvánky do skupin/sešitů zobrazené jako zprávy (klíč = ID zprávy). */
    private java.util.Map<String, com.otutom.notes.data.Db.GroupInvite> invites =
            new java.util.HashMap<>();

    private void reload(boolean scrollBottom) {
        if (!group) invites = app.db.getGroupInvitesFor(convId);
        if (scrollBottom) stick = true;
        // Pozice, kterou má obnova okna zachovat (nová zpráva, změna stavu).
        String keepId = null;
        int keepTop = 0;
        if (list != null && list.getChildCount() > 0 && !messages.isEmpty() && !stick) {
            int first = list.getFirstVisiblePosition();
            if (first >= 0 && first < messages.size()) {
                keepId = messages.get(first).id;
                View v = list.getChildAt(0);
                keepTop = v == null ? 0 : v.getTop() - list.getPaddingTop();
            }
        }
        List<Message> loaded = null;
        if (anchorId != null) {
            // Skok na konkrétní zprávu (hledání, citace) – okno kolem ní.
            loaded = app.db.getMessagesAround(group, convId, anchorId, 2 * PAGE);
            anchorId = null;
            if (loaded != null && !loaded.isEmpty()) {
                Message last = loaded.get(loaded.size() - 1);
                atNewest = app.db.getMessagesBeside(group, convId, last.timestamp, last.id,
                        false, 1).isEmpty();
                hasOlder = true;
                keepId = null;
                stick = false;
            }
        }
        if ((loaded == null || loaded.isEmpty()) && !scrollBottom && !messages.isEmpty()) {
            // Obnova právě zobrazeného okna (nové zprávy, smazání, stavy).
            Message first = messages.get(0);
            Message last = messages.get(messages.size() - 1);
            loaded = atNewest
                    ? app.db.getMessagesRange(group, convId, first.timestamp, first.id, 0, null,
                            MAX_WINDOW + PAGE)
                    : app.db.getMessagesRange(group, convId, first.timestamp, first.id,
                            last.timestamp, last.id, MAX_WINDOW + PAGE);
        }
        if (loaded == null || loaded.isEmpty()) {
            loaded = app.db.getMessages(group, convId, PAGE);
            atNewest = true;
            hasOlder = loaded.size() >= PAGE;
        }
        messages.clear();
        byId.clear();
        quoteCache.clear();
        messages.addAll(loaded);
        for (Message m : messages) byId.put(m.id, m);
        tagMap = app.db.getTagsForMessages(idsOf(messages));
        if (adapter != null) adapter.notifyDataSetChanged();
        app.db.markConversationRead(group, convId);
        String jump = scrollTo;
        scrollTo = null;
        if (list != null) {
            final String keep = keepId;
            final int keepOffset = keepTop;
            list.post(() -> {
                if (jump != null) {
                    int i = indexOf(jump);
                    if (i >= 0) {
                        list.setSelection(Math.max(0, i - 1));
                        return;
                    }
                }
                if (stick) {
                    toEnd();
                } else if (keep != null) {
                    int i = indexOf(keep);
                    if (i >= 0) list.setSelectionFromTop(i, keepOffset);
                }
            });
        }
        updateSubtitle();
        lastRevision = app.db.conversationRevision(group, convId);
    }

    /** Na úplný konec poslední zprávy, i když je delší než obrazovka (seznam si posun nad rámec sám srovná). */
    private void toEnd() {
        if (stick && atNewest && !messages.isEmpty()) list.setSelectionFromTop(messages.size() - 1, -1000000);
    }

    private boolean atEnd() {
        int n = list.getChildCount();
        return atNewest && n > 0 && list.getLastVisiblePosition() >= messages.size() - 1
                && list.getChildAt(n - 1).getBottom() <= list.getHeight() - list.getPaddingBottom() + Ui.dp(this, 48);
    }

    /** Tlačítko dolů: když okno nesahá k nejnovějším, nebo je konec daleko. */
    private void updateJumpButton(int first, int visible, int total) {
        if (jumpNewest == null) return;
        boolean show = total > 0 && (!atNewest || first + visible < total - 3);
        int want = show ? View.VISIBLE : View.GONE;
        if (jumpNewest.getVisibility() != want) jumpNewest.setVisibility(want);
    }

    private void jumpToNewest() {
        if (!atNewest) {
            reload(true); // načte poslední stránku a odroluje na konec
        } else {
            stick = true;
            toEnd();
        }
        jumpNewest.setVisibility(View.GONE);
    }

    private static List<String> idsOf(List<Message> list) {
        List<String> ids = new ArrayList<>(list.size());
        for (Message m : list) ids.add(m.id);
        return ids;
    }

    private int indexOf(String id) {
        for (int i = 0; i < messages.size(); i++) {
            if (messages.get(i).id.equals(id)) return i;
        }
        return -1;
    }

    /** Doroloval nahoru: přidat starší stránku a nechat obsah na místě. */
    private void loadOlder() {
        if (paging || !hasOlder || messages.isEmpty() || list == null) return;
        paging = true;
        try {
            Message first = messages.get(0);
            List<Message> older = app.db.getMessagesBeside(group, convId, first.timestamp,
                    first.id, true, PAGE);
            if (older.size() < PAGE) hasOlder = false;
            if (older.isEmpty()) return;
            int pos = list.getFirstVisiblePosition();
            View v = list.getChildAt(0);
            int top = v == null ? 0 : v.getTop() - list.getPaddingTop();
            messages.addAll(0, older);
            for (Message m : older) byId.put(m.id, m);
            tagMap.putAll(app.db.getTagsForMessages(idsOf(older))); // štítky i u přinačtených
            // Okno nesmí růst donekonečna – uvolní se nejnovější konec.
            while (messages.size() > MAX_WINDOW) {
                byId.remove(messages.remove(messages.size() - 1).id);
                atNewest = false;
            }
            adapter.notifyDataSetChanged();
            list.setSelectionFromTop(pos + older.size(), top);
        } finally {
            paging = false;
        }
    }

    /** V okně ze starší historie doroloval dolů: přidat novější stránku. */
    private void loadNewer() {
        if (paging || atNewest || messages.isEmpty() || list == null) return;
        paging = true;
        try {
            Message last = messages.get(messages.size() - 1);
            List<Message> newer = app.db.getMessagesBeside(group, convId, last.timestamp,
                    last.id, false, PAGE);
            if (newer.size() < PAGE) atNewest = true;
            if (newer.isEmpty()) return;
            int pos = list.getFirstVisiblePosition();
            View v = list.getChildAt(0);
            int top = v == null ? 0 : v.getTop() - list.getPaddingTop();
            messages.addAll(newer);
            for (Message m : newer) byId.put(m.id, m);
            tagMap.putAll(app.db.getTagsForMessages(idsOf(newer)));
            int removed = 0;
            while (messages.size() > MAX_WINDOW) {
                byId.remove(messages.remove(0).id);
                removed++;
                hasOlder = true;
            }
            adapter.notifyDataSetChanged();
            list.setSelectionFromTop(Math.max(0, pos - removed), top);
        } finally {
            paging = false;
        }
    }

    /** Citovaná zpráva, i když je mimo načtené okno. */
    private Message quoted(String id) {
        Message m = byId.get(id);
        if (m != null) return m;
        if (quoteCache.containsKey(id)) return quoteCache.get(id);
        m = app.db.getMessage(id);
        if (m != null && (group ? !m.group || !convId.equals(m.groupId)
                : m.group || !convId.equals(m.peerId))) {
            m = null; // jen zprávy z této konverzace
        }
        quoteCache.put(id, m);
        return m;
    }

    /** Skok na zprávu: v okně odroluje, jinak načte okno kolem ní. */
    private boolean jumpTo(String id) {
        if (id == null) return false;
        int i = indexOf(id);
        if (i >= 0) {
            stick = false;
            list.setSelection(Math.max(0, i - 2));
            return true;
        }
        if (quoted(id) == null) return false;
        anchorId = id;
        scrollTo = id;
        reload(false);
        return true;
    }

    @Override
    protected void onTick() {
        String rev = app.db.conversationRevision(group, convId);
        if (!rev.equals(lastRevision)) {
            lastRevision = rev;
            reload(false);
        } else {
            updateSubtitle();
        }
    }

    private void send() {
        String text = input.getText().toString();
        if (text.trim().isEmpty() && pendingAttachment == null) return;
        if (text.length() > Protocol.MAX_TEXT) {
            Ui.toast(this, getString(R.string.message_too_long));
            return;
        }
        try {
            if (group) {
                engine.sendGroupPost(convId, text, replyTo, pendingAttachment);
            } else {
                engine.sendText(convId, text, replyTo, pendingAttachment);
            }
            input.setText("");
            if (pendingAttachment != null) clearAttachment();
            cancelReply();
            reload(true);
        } catch (Throwable t) {
            Ui.toast(this, t.getMessage() == null ? getString(R.string.send_failed) : t.getMessage());
        }
    }

    private void pickAttachment() {
        Dialogs.Builder b = new Dialogs.Builder(this);
        b.setTitle(R.string.attach);
        String[] items = {getString(R.string.attach_image), getString(R.string.attach_file)};
        b.setItems(items, (d, which) -> {
            Intent i = new Intent(Intent.ACTION_GET_CONTENT);
            i.addCategory(Intent.CATEGORY_OPENABLE);
            i.setType(which == 0 ? "image/*" : "*/*");
            try {
                startActivityForResult(Intent.createChooser(i, getString(R.string.attach)), REQ_PICK);
            } catch (Throwable t) {
                Ui.toast(this, getString(R.string.no_app_for_file));
            }
        });
        b.show();
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if ((requestCode != REQ_PICK && requestCode != REQ_IMPORT) || resultCode != RESULT_OK || data == null) return;
        Uri uri = data.getData();
        if (uri == null) return;
        if (requestCode == REQ_IMPORT) {
            importMessages(uri);
            return;
        }
        prepareAttachment(uri, false);
    }

    private void prepareAttachment(Uri uri, boolean force) {
        preparing = true;
        attachLabel.setText(getString(R.string.loading));
        attachBar.setVisibility(View.VISIBLE);
        new Thread(() -> {
            try {
                PreparedAttachment p = AttachmentStore.prepare(this, uri, force);
                runOnUiThread(() -> {
                    preparing = false;
                    pendingAttachment = p;
                    attachLabel.setText(p.name + " · " + AttachmentStore.humanSize(p.size)
                            + " · " + getString(R.string.attachment_ready));
                });
            } catch (AttachmentStore.TooLargeException e) {
                runOnUiThread(() -> {
                    preparing = false;
                    attachBar.setVisibility(View.GONE);
                    if (e.canOverride()) {
                        Dialogs.confirm(this, getString(R.string.attachment_over_limit_title),
                                getString(R.string.attachment_over_limit_q,
                                        AttachmentStore.humanSize(e.size),
                                        AttachmentStore.humanSize(e.limit)),
                                getString(R.string.send_anyway),
                                () -> prepareAttachment(uri, true));
                    } else {
                        Ui.toast(this, getString(R.string.attachment_too_large));
                    }
                });
            } catch (AttachmentStore.UnsupportedImageException e) {
                runOnUiThread(() -> {
                    preparing = false;
                    attachBar.setVisibility(View.GONE);
                    Ui.toast(this, getString(R.string.attachment_unsupported));
                });
            } catch (Throwable e) {
                runOnUiThread(() -> {
                    preparing = false;
                    attachBar.setVisibility(View.GONE);
                    Ui.toast(this, getString(R.string.attachment_compress_failed));
                });
            }
        }, "vatra-attach").start();
    }

    private void clearAttachment() {
        if (pendingAttachment != null && pendingAttachment.file != null) {
            pendingAttachment.file.delete();
        }
        pendingAttachment = null;
        attachBar.setVisibility(View.GONE);
    }

    private void setReply(Message m) {
        replyTo = m.id;
        String author = m.authorName;
        if (m.authorId != null && m.authorId.equals(IdentityStore.get(this).id)) {
            author = getString(R.string.group_you);
        }
        String preview = com.otutom.notes.data.Db.preview(m);
        replyLabel.setText(getString(R.string.replying_to, author == null ? "" : author)
                + ": " + preview);
        replyBar.setVisibility(View.VISIBLE);
        input.requestFocus();
        InputMethodManager imm = (InputMethodManager) getSystemService(INPUT_METHOD_SERVICE);
        if (imm != null) imm.showSoftInput(input, InputMethodManager.SHOW_IMPLICIT);
    }

    /** Odkaz v horním proužku odscrolluje na původní zprávu. */
    private void scrollToReply() {
        if (replyTo == null) return;
        if (!jumpTo(replyTo)) Ui.toast(this, getString(R.string.message_not_found));
    }

    private void scrollToMessage(String id) {
        if (!jumpTo(id)) Ui.toast(this, getString(R.string.message_not_found));
    }

    private void cancelReply() {
        replyTo = null;
        replyBar.setVisibility(View.GONE);
    }

    // ------------------------------------------------------------------ menu zprávy

    private void messageMenu(Message m) {
        // Zvýrazníme přesně tu zprávu, ke které menu patří – v chatě je
        // jinak více stejných bublin a není poznat, která se ovládá.
        menuMessageId = m.id;
        if (adapter != null) adapter.notifyDataSetChanged();
        List<String> items = new ArrayList<>();
        final List<Integer> actions = new ArrayList<>();
        if (m.text != null && !m.text.isEmpty()) {
            items.add(getString(R.string.copy));
            actions.add(1);
        }
        items.add(getString(R.string.reply));
        actions.add(2);
        items.add(getString(R.string.edit_tags));
        actions.add(3);
        if (m.hasAttachment() && m.attachmentPath == null) {
            items.add(getString(R.string.download_attachment));
            actions.add(4);
        } else if (m.hasAttachment()) {
            items.add(getString(R.string.open_attachment));
            actions.add(5);
        }
        items.add(getString(R.string.message_info));
        actions.add(6);
        items.add(getString(R.string.select_messages));
        actions.add(8);
        items.add(getString(R.string.delete_message));
        actions.add(7);
        Dialogs.Box dialog = new Dialogs.Builder(this)
                .setCustomTitle(menuTitle(m))
                .setItems(items.toArray(new String[0]), (d, which) -> {
                    int a = actions.get(which);
                    if (a == 1) {
                        Ui.copy(this, getString(R.string.copy_message), copyText(m));
                    } else if (a == 2) {
                        setReply(m);
                    } else if (a == 3) {
                        editTags(m);
                    } else if (a == 4) {
                        engine.downloadAttachment(m);
                    } else if (a == 5) {
                        AttachmentStore.open(this, m);
                    } else if (a == 6) {
                        messageInfo(m);
                    } else if (a == 7) {
                        confirmDelete(java.util.Collections.singletonList(m));
                    } else if (a == 8) {
                        startSelection(m);
                    }
                })
                .create();
        dialog.setOnDismissListener(d -> {
            menuMessageId = null;
            if (adapter != null) adapter.notifyDataSetChanged();
        });
        dialog.show();
        // Menu nesmí chat úplně zatmavit, aby bylo zvýraznění vidět.
        try {
            dialog.getWindow().setDimAmount(0.15f);
        } catch (Throwable ignored) {
        }
    }

    /** Titulek menu: „Možnosti zprávy“ + zkrácený text nebo název přílohy. */
    private View menuTitle(Message m) {
        LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(Ui.dp(this, 24), Ui.dp(this, 22), Ui.dp(this, 24), Ui.dp(this, 6));
        String author = m.authorName;
        if (author == null || author.trim().isEmpty()) {
            author = m.authorId == null ? "" : NetInfo.shortId(m.authorId);
        }
        if (!author.isEmpty()) {
            LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(
                    Ui.dp(this, 36), Ui.dp(this, 36));
            alp.rightMargin = Ui.dp(this, 12);
            row.addView(Ui.avatar(this, author, 36), alp);
        }
        LinearLayout title = Ui.linear(this, LinearLayout.VERTICAL);
        title.addView(Ui.text(this, getString(R.string.message_options), 19, Ui.TEXT, true));
        String preview = menuPreview(m);
        if (!preview.isEmpty()) {
            TextView p = Ui.text(this, preview, 13, Ui.TEXT2, false);
            p.setMaxLines(2);
            p.setEllipsize(TextUtils.TruncateAt.END);
            p.setPadding(0, Ui.dp(this, 4), 0, 0);
            title.addView(p);
        }
        row.addView(title, new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        return row;
    }

    private String menuPreview(Message m) {
        if (m.text != null && !m.text.trim().isEmpty()) {
            String s = m.text.trim().replace('\n', ' ');
            if (s.length() > 110) s = s.substring(0, 110).trim() + "…";
            return "„" + s + "“";
        }
        if (m.attachmentName != null && !m.attachmentName.isEmpty()) {
            return "📎 " + m.attachmentName;
        }
        return "";
    }

    private String copyText(Message m) {
        if (m.text != null && !m.text.trim().isEmpty()) return m.text;
        if (m.attachmentName != null) return m.attachmentName;
        return "";
    }

    /** Krátké české označení přenosové cesty pro stav doručení. */
    private String transportLabel(String transport) {
        if (transport == null) return "";
        if ("Bluetooth".equals(transport) || "BLE".equals(transport)) {
            return getString(R.string.net_ble);
        }
        if ("Tailscale".equals(transport)) return getString(R.string.net_tailscale);
        if ("LAN".equals(transport)) return getString(R.string.net_lan);
        return transport;
    }

    private void editTags(Message m) {
        showTagDialog(m);
    }

    /** Dialog štítků pro jednu konkrétní zprávu – existující štítky nahradí. */
    private void showTagDialog(Message m) {
        if (m == null) return;
        List<String> current = app.db.getTags(m.id);
        EditText e = Ui.input(this, getString(R.string.tags_hint),
                android.text.InputType.TYPE_CLASS_TEXT);
        e.setText(TextUtils.join(", ", current));

        LinearLayout wrap = Ui.linear(this, LinearLayout.VERTICAL);
        int pad = Ui.dp(this, 24);
        wrap.setPadding(pad, Ui.dp(this, 8), pad, Ui.dp(this, 4));
        wrap.addView(e, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.WRAP_CONTENT));

        List<String> known = app.db.getConversationTags(group, convId);
        if (!known.isEmpty()) {
            TextView hint = Ui.text(this, getString(R.string.tags_existing), 13, Ui.TEXT2, false);
            hint.setPadding(0, Ui.dp(this, 10), 0, Ui.dp(this, 4));
            wrap.addView(hint);
            LinearLayout chips = Ui.linear(this, LinearLayout.HORIZONTAL);
            for (String t : known) {
                TextView chip = Ui.chip(this, t, false);
                chip.setOnClickListener(v -> appendTag(e, t));
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                lp.rightMargin = Ui.dp(this, 4);
                chips.addView(chip, lp);
            }
            HorizontalScrollView hs = new HorizontalScrollView(this);
            hs.setHorizontalScrollBarEnabled(false);
            hs.addView(chips);
            wrap.addView(hs);
        }

        Dialogs.Box dialog = new Dialogs.Builder(this)
                .setTitle(getString(R.string.edit_tags))
                .setView(wrap)
                .setPositiveButton(R.string.save, null)
                .setNegativeButton(R.string.cancel, null)
                .create();
        dialog.setOnShowListener(x -> dialog.getButton(Dialogs.BUTTON_POSITIVE)
                .setOnClickListener(v -> {
                    List<String> tags = parseTags(e.getText().toString());
                    app.db.setTags(m.id, tags);
                    Bus.post(Bus.REFRESH, null);
                    dialog.dismiss();
                    reload(false);
                    Ui.toast(this, getString(R.string.tags_saved));
                }));
        dialog.show();
    }

    private static List<String> parseTags(String s) {
        List<String> tags = new ArrayList<>();
        for (String part : s.split(",")) {
            String t = part.trim();
            if (!t.isEmpty()) tags.add(t);
        }
        return tags;
    }

    private void appendTag(EditText e, String tag) {
        List<String> tags = parseTags(e.getText().toString());
        for (String t : tags) if (t.equalsIgnoreCase(tag)) return;
        String s = e.getText().toString().trim();
        if (!s.isEmpty() && !s.endsWith(",")) s += ", ";
        e.setText(s + tag);
        e.setSelection(e.getText().length());
    }

    // ------------------------------------------------------------------ info o zprávě

    private void messageInfo(Message m) {
        StringBuilder sb = new StringBuilder();
        sb.append(getString(R.string.message_author)).append(": ")
                .append(m.authorName == null ? NetInfo.shortId(m.authorId) : m.authorName)
                .append('\n');
        sb.append(getString(R.string.message_time)).append(": ").append(Ui.dateTime(m.timestamp)).append('\n');
        sb.append(getString(R.string.message_id)).append(": ").append(m.id).append('\n');
        if (m.hasAttachment()) {
            sb.append(getString(R.string.attach)).append(": ").append(m.attachmentName)
                    .append(" (").append(AttachmentStore.humanSize(m.attachmentSize)).append(")\n");
        }
        sb.append('\n').append(m.state == Protocol.STATE_DELIVERED_BT ? getString(R.string.delivered_bt)
                : m.state == Protocol.STATE_DELIVERED
                        ? getString(m.group ? R.string.delivered_all : R.string.delivered)
                : m.state == Protocol.STATE_SENT ? getString(R.string.sent_state)
                : m.state == Protocol.STATE_QUEUED ? getString(R.string.queued)
                : getString(R.string.received));
        Dialogs.info(this, getString(R.string.message_info), sb.toString());
    }

    // ------------------------------------------------------------------ menu skupiny

    private void openSearch() {
        Intent i = new Intent(this, SearchActivity.class);
        if (group) i.putExtra(SearchActivity.EXTRA_GROUP, convId);
        else i.putExtra(SearchActivity.EXTRA_PEER, convId);
        startActivity(i);
    }

    private void openTags() {
        Intent i = new Intent(this, TagsActivity.class);
        if (group) i.putExtra(TagsActivity.EXTRA_GROUP, convId);
        else i.putExtra(TagsActivity.EXTRA_PEER, convId);
        startActivity(i);
    }

    private void renameGroup() {
        Dialogs.prompt(this, getString(R.string.rename_group), getString(R.string.group_name),
                groupObj.name, false, false, text -> {
                    try {
                        engine.renameGroup(convId, text);
                        Ui.toast(this, getString(R.string.group_renamed));
                        reload(false);
                    } catch (Throwable t) {
                        Ui.toast(this, t.getMessage());
                    }
                });
    }

    private void groupMenu() {
        String[] items = {getString(R.string.group_members), getString(R.string.invite_members),
                getString(R.string.select_messages), getString(R.string.clear_chat),
                getString(R.string.rename_group), getString(R.string.import_messages),
                getString(R.string.leave_group)};
        new Dialogs.Builder(this)
                .setTitle(groupObj.name)
                .setItems(items, (d, which) -> {
                    if (which == 4) renameGroup();
                    else if (which == 0) showMembers();
                    else if (which == 1) inviteMember();
                    else if (which == 2) startSelection(null);
                    else if (which == 3) clearChat();
                    else if (which == 5) pickImport();
                    else Dialogs.confirm(this, getString(R.string.leave_group),
                            getString(R.string.leave_group_q, groupObj.name),
                            getString(R.string.leave_group), () -> {
                                engine.leaveGroup(convId);
                                finish();
                            });
                })
                .show();
    }

    private void pickImport() {
        try {
            startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                    .setType("*/*"), REQ_IMPORT);
        } catch (Exception e) {
            Ui.toast(this, getString(R.string.no_app_for_file));
        }
    }

    /** Čtení i ukládání běží mimo hlavní vlákno: každá zpráva se podepisuje. */
    private void importMessages(Uri uri) {
        importThread(() -> {
            java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream();
            try (java.io.InputStream in = getContentResolver().openInputStream(uri)) {
                if (in == null) throw new java.io.IOException(getString(R.string.error));
                byte[] buf = new byte[65536];
                int r;
                // O kousek víc než limit stačí, aby soubor odmítlo ověření.
                while (out.size() <= MessageImport.MAX_FILE && (r = in.read(buf)) > 0) out.write(buf, 0, r);
            }
            List<MessageImport.Item> items = MessageImport.read(out.toByteArray());
            onImportUi(() -> Dialogs.confirm(this, getString(R.string.import_messages_title, groupObj.name),
                    getString(R.string.import_messages_msg, items.size()), getString(R.string.import_messages_yes), () -> {
                        Ui.toast(this, getString(R.string.loading));
                        importThread(() -> {
                            Engine.ImportResult r = engine.importMessages(convId, items);
                            onImportUi(() -> {
                                reload(false);
                                Ui.toast(this, getString(R.string.import_messages_done, r.added, r.same)
                                        + (r.deleted > 0 ? getString(R.string.import_messages_deleted, r.deleted) : ""));
                            });
                        });
                    }));
        });
    }

    private interface ImportStep { void run() throws Exception; }

    private void importThread(ImportStep r) {
        new Thread(() -> {
            try {
                r.run();
            } catch (Exception | OutOfMemoryError e) {
                onImportUi(() -> new Dialogs.Builder(this).setTitle(R.string.import_messages)
                        .setMessage(e instanceof Exception && e.getMessage() != null ? e.getMessage() : getString(R.string.error))
                        .setPositiveButton(R.string.ok, null).show());
            }
        }, "notesotutom-import").start();
    }

    private void onImportUi(Runnable r) {
        runOnUiThread(() -> {
            if (!isFinishing() && !isDestroyed()) r.run();
        });
    }

    /** Menu přímého chatu: informace o kontaktu, výběr zpráv, vyčištění. */
    private void chatMenu() {
        String[] items = {getString(R.string.device_title), getString(R.string.access),
                getString(R.string.select_messages), getString(R.string.clear_chat)};
        new Dialogs.Builder(this)
                .setTitle(contact.name)
                .setItems(items, (d, which) -> {
                    if (which == 0) com.otutom.notes.ui.DeviceDialog.show(this, contact.id);
                    else if (which == 1) com.otutom.notes.ui.AccessDialog.show(this, contact.id);
                    else if (which == 2) startSelection(null);
                    else clearChat();
                })
                .show();
    }

    private void clearChat() {
        // S jiným zařízením jde chat vyčistit i u něj.
        if (!group) {
            new Dialogs.Builder(this).setTitle(R.string.clear_chat).setMessage(R.string.clear_chat_both_q)
                    .setPositiveButton(R.string.clear_chat_both, (d, w) -> {
                        exitSelection();
                        quoteCache.clear();
                        engine.clearConversationEverywhere(convId);
                    })
                    .setNeutralButton(R.string.clear_chat_here, (d, w) -> {
                        exitSelection();
                        quoteCache.clear();
                        engine.clearConversation(false, convId);
                    })
                    .setNegativeButton(R.string.cancel, null).show();
            return;
        }
        Dialogs.confirm(this, getString(R.string.clear_chat), getString(R.string.clear_chat_q),
                getString(R.string.clear_chat), () -> {
                    exitSelection();
                    quoteCache.clear();
                    engine.clearConversation(group, convId);
                });
    }

    // ------------------------------------------------------------------ výběr více zpráv

    private void startSelection(Message first) {
        selecting = true;
        selected.clear();
        if (first != null) selected.put(first.id, first);
        if (replyBar != null && replyBar.getVisibility() == View.VISIBLE) cancelReply();
        hideKeyboard();
        if (composerView != null) composerView.setVisibility(View.GONE);
        if (attachBar != null) attachBar.setVisibility(View.GONE);
        selectBar.setVisibility(View.VISIBLE);
        updateSelectBar();
        if (first == null) Ui.toast(this, getString(R.string.select_nothing));
    }

    private void hideKeyboard() {
        try {
            InputMethodManager imm = (InputMethodManager) getSystemService(INPUT_METHOD_SERVICE);
            if (imm != null && input != null) imm.hideSoftInputFromWindow(input.getWindowToken(), 0);
        } catch (Throwable ignored) {
        }
    }

    private void toggleSelected(Message m) {
        if (m == null) return;
        if (selected.remove(m.id) == null) selected.put(m.id, m);
        updateSelectBar();
    }

    private void exitSelection() {
        if (!selecting) return;
        selecting = false;
        selected.clear();
        selectBar.setVisibility(View.GONE);
        if (composerView != null) composerView.setVisibility(View.VISIBLE);
        if (attachBar != null && pendingAttachment != null) attachBar.setVisibility(View.VISIBLE);
        if (adapter != null) adapter.notifyDataSetChanged();
    }

    private void updateSelectBar() {
        selectLabel.setText(getString(R.string.selected_count, selected.size()));
        if (adapter != null) adapter.notifyDataSetChanged();
    }

    private void deleteSelected() {
        if (selected.isEmpty()) {
            Ui.toast(this, getString(R.string.select_nothing));
            return;
        }
        confirmDelete(new ArrayList<>(selected.values()));
    }

    /** Smazání jedné i více zpráv: jen na tomto zařízení, nebo u všech v konverzaci. */
    private void confirmDelete(List<Message> list) {
        if (list.isEmpty()) return;
        boolean one = list.size() == 1;
        new Dialogs.Builder(this)
                .setTitle(one ? getString(R.string.delete_message)
                        : getString(R.string.delete_messages_title, list.size()))
                .setMessage(one ? R.string.delete_message_q : R.string.delete_messages_q)
                .setDanger(true)
                .setPositiveButton(R.string.delete_everywhere, (d, w) -> {
                    exitSelection();
                    engine.deleteMessages(list, true);
                })
                .setNeutralButton(R.string.delete_here, (d, w) -> {
                    exitSelection();
                    engine.deleteMessages(list, false);
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private void showMembers() {
        com.otutom.notes.ui.MembersDialog.show(this, convId);
    }

    private void showMembersOld() {
        List<Member> members = app.db.getActiveMembers(convId);
        String selfId = IdentityStore.get(this).id;
        LinearLayout box = Ui.linear(this, LinearLayout.VERTICAL);
        int pad = Ui.dp(this, 24);
        box.setPadding(pad, Ui.dp(this, 8), pad, Ui.dp(this, 4));
        final Dialogs.Box[] holder = new Dialogs.Box[1];
        for (Member m : members) {
            LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(0, Ui.dp(this, 7), 0, Ui.dp(this, 7));
            row.addView(Ui.avatar(this, m.name, 38));
            LinearLayout col = Ui.linear(this, LinearLayout.VERTICAL);
            String name = m.name == null || m.name.isEmpty() ? NetInfo.shortId(m.peerId) : m.name;
            if (m.peerId.equals(IdentityStore.get(this).id)) name += " (" + getString(R.string.group_you) + ")";
            col.addView(Ui.text(this, name, 16, Ui.TEXT, true));
            String status = m.status == Protocol.MEMBER_INVITED
                    ? getString(R.string.member_invited_waiting)
                    : engine.isOnline(m.peerId) ? getString(R.string.member_online)
                    : getString(R.string.member_offline);
            col.addView(Ui.text(this, status, 13,
                    m.status == Protocol.MEMBER_INVITED ? Ui.WARN
                            : engine.isOnline(m.peerId) ? Ui.GREEN_DARK : Ui.TEXT2, false));
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            clp.leftMargin = Ui.dp(this, 10);
            row.addView(col, clp);
            if (!m.peerId.equals(selfId)) {
                final String targetId = m.peerId;
                final String targetName = name;
                row.setClickable(true);
                row.setOnClickListener(v -> {
                    if (holder[0] != null) holder[0].dismiss();
                    Dialogs.confirm(this, getString(R.string.kick_member),
                            getString(R.string.kick_member_q, targetName),
                            getString(R.string.kick_member),
                            () -> {
                                engine.kickFromGroup(convId, targetId);
                                showMembers();
                            });
                });
            }
            box.addView(row);
        }
        TextView note = Ui.text(this, getString(R.string.group_history_note), 13, Ui.TEXT2, false);
        note.setPadding(0, Ui.dp(this, 10), 0, 0);
        note.setLineSpacing(Ui.dp(this, 2), 1f);
        box.addView(note);
        TextView hint = Ui.text(this, getString(R.string.kick_hint), 13, Ui.TEXT2, false);
        hint.setPadding(0, Ui.dp(this, 6), 0, 0);
        box.addView(hint);
        holder[0] = new Dialogs.Builder(this)
                .setTitle(R.string.group_members_and_invites)
                .setView(box)
                .setPositiveButton(R.string.ok, null)
                .show();
    }

    private void inviteMember() {
        List<Member> members = app.db.getActiveMembers(convId);
        List<Contact> candidates = new ArrayList<>();
        for (Contact c : app.db.getContacts()) {
            boolean present = false;
            for (Member m : members) if (m.peerId.equals(c.id)) present = true;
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
                    engine.inviteToGroup(convId, candidates.get(which).id);
                    Ui.toast(this, getString(R.string.group_history_note));
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    // ------------------------------------------------------------------ adaptér

    /** Výjimečná zpráva: pozvánka do skupiny / sešitu s Přijmout / Odmítnout. */
    private View inviteCard(Message m, com.otutom.notes.data.Db.GroupInvite inv) {
        LinearLayout outer = Ui.linear(this, LinearLayout.VERTICAL);
        outer.setPadding(Ui.dp(this, 16), Ui.dp(this, 6), Ui.dp(this, 16), Ui.dp(this, 6));
        LinearLayout card = Ui.linear(this, LinearLayout.VERTICAL);
        card.setBackground(Ui.rounded(this, Ui.GREEN_LIGHT, Ui.GREEN, 14, 1));
        card.setPadding(Ui.dp(this, 14), Ui.dp(this, 12), Ui.dp(this, 14), Ui.dp(this, 12));
        card.addView(Ui.text(this, getString(inv.notebook() ? R.string.invite_card_notebook
                : inv.pluginSpace() ? R.string.invite_card_plugin
                : R.string.invite_card_group), 14, Ui.TEXT2, false));
        card.addView(Ui.text(this, inv.name == null ? "" : inv.name, 18, Ui.TEXT, true));
        card.addView(Ui.text(this, Ui.time(m.timestamp), 12, Ui.TEXT2, false));
        if (inv.state == com.otutom.notes.net.Engine.INVITE_PENDING) {
            LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
            row.setPadding(0, Ui.dp(this, 10), 0, 0);
            Button decline = Ui.button(this, getString(R.string.decline), false);
            Button accept = Ui.button(this, getString(R.string.accept), true);
            LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            blp.rightMargin = Ui.dp(this, 8);
            row.addView(decline, blp);
            row.addView(accept, new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            final String gid = inv.groupId;
            accept.setOnClickListener(v -> {
                if (!engine.answerGroupInvite(gid, true)) {
                    Ui.toast(this, getString(R.string.invite_answer_failed));
                }
                reload(false);
            });
            decline.setOnClickListener(v -> {
                engine.answerGroupInvite(gid, false);
                reload(false);
            });
            card.addView(row);
        } else {
            boolean ok = inv.state == com.otutom.notes.net.Engine.INVITE_ACCEPTED;
            card.addView(Ui.text(this, getString(ok ? R.string.invite_accepted
                    : R.string.invite_declined), 16, ok ? Ui.GREEN_DARK : Ui.TEXT2, true));
        }
        outer.addView(card, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        return outer;
    }

    private View imageTool(int icon, int label, View.OnClickListener click) {
        View b = Ui.iconButton(this, icon, getString(label), Ui.WHITE, 38, click);
        b.setBackground(Ui.round(0x99000000, Ui.dp(this, 19)));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(Ui.dp(this, 38), Ui.dp(this, 38));
        lp.leftMargin = Ui.dp(this, 6);
        b.setLayoutParams(lp);
        return b;
    }

    /** Prohlížeč se všemi staženými obrázky načtenými v chatu. */
    private void openImageViewer(Message current) {
        List<ImageViewerActivity.Item> items = new ArrayList<>();
        int index = 0;
        for (Message x : messages) {
            if (!x.isImage() || x.attachmentPath == null
                    || !AttachmentStore.exists(this, x.attachmentId)) continue;
            if (x.id.equals(current.id)) index = items.size();
            items.add(new ImageViewerActivity.Item(x.attachmentId, x.attachmentName, x.attachmentMime));
        }
        if (items.isEmpty()) AttachmentStore.open(this, current);
        else ImageViewerActivity.open(this, items, index);
    }

    private final class MessageAdapter extends BaseAdapter {
        @Override public int getCount() { return messages.size(); }
        @Override public Object getItem(int position) { return messages.get(position); }
        @Override public long getItemId(int position) { return position; }

        @Override
        public View getView(int position, View convertView, ViewGroup parent) {
            Message m = messages.get(position);
            com.otutom.notes.data.Db.GroupInvite inv = invites.get(m.id);
            if (inv != null) return inviteCard(m, inv);
            boolean outgoing = !m.incoming;
            boolean selfGroup = m.group && m.authorId.equals(IdentityStore.get(ChatActivity.this).id);
            if (selfGroup) outgoing = true;

            LinearLayout outer = Ui.linear(ChatActivity.this, LinearLayout.HORIZONTAL);
            // Ve skupině mají bubliny klasický vzhled jako v přímém chatu,
            // jen vyplní celou šířku. Text zůstává zarovnaný vlevo.
            outer.setGravity(outgoing ? Gravity.END : Gravity.START);
            int side = Ui.dp(ChatActivity.this, 8);
            outer.setPadding(side, Ui.dp(ChatActivity.this, 2),
                    side, Ui.dp(ChatActivity.this, 2));

            LinearLayout bubble = Ui.linear(ChatActivity.this, LinearLayout.VERTICAL);
            boolean marked = m.id.equals(menuMessageId);
            GradientDrawable bg = new GradientDrawable();
            bg.setColor(marked && !outgoing ? Ui.GREEN_LIGHT
                    : (outgoing ? Ui.SENT : Ui.CARD));
            float r = Ui.dp(ChatActivity.this, 16);
            float s = Ui.dp(ChatActivity.this, 4);
            if (outgoing) {
                bg.setCornerRadii(new float[]{r, r, s, s, r, r, r, r});
            } else {
                bg.setCornerRadii(new float[]{s, s, r, r, r, r, r, r});
            }
            if (marked) {
                bg.setStroke(Math.max(2, Ui.dp(ChatActivity.this, 2.5f)), Ui.GREEN);
            } else if (!outgoing) {
                bg.setStroke(Math.max(1, Ui.dp(ChatActivity.this, 0.6f)), Ui.DIVIDER);
            }
            bubble.setBackground(bg);
            bubble.setPadding(Ui.dp(ChatActivity.this, 10), Ui.dp(ChatActivity.this, 7),
                    Ui.dp(ChatActivity.this, 8), Ui.dp(ChatActivity.this, 7));
            // Krátké zprávy musí mít dost místa na čas a tlačítko kopírování,
            // jinak se čas zlomí po jednotlivých znacích.
            bubble.setMinimumWidth(Ui.dp(ChatActivity.this, 116));

            LinearLayout head = Ui.linear(ChatActivity.this, LinearLayout.HORIZONTAL);
            head.setGravity(Gravity.CENTER_VERTICAL);
            StringBuilder meta = new StringBuilder();
            if (m.group && !selfGroup && m.authorName != null && !m.authorName.isEmpty()) {
                meta.append(m.authorName).append("  ·  ");
            }
            meta.append(Ui.time(m.timestamp));
            TextView metaView = Ui.text(ChatActivity.this, meta.toString(), 11,
                    outgoing ? 0xF2FFFFFF : Ui.TEXT2, false);
            // Čas nesmí zlomit řádek; u skupin se zkrátí jméno autora zleva,
            // aby zůstal vidět čas.
            metaView.setSingleLine(true);
            metaView.setEllipsize(TextUtils.TruncateAt.START);
            if (m.group && !selfGroup && m.authorName != null) {
                metaView.setTextColor(outgoing ? 0xF2FFFFFF : Ui.readableOn(Ui.avatarColor(m.authorName), Ui.CARD));
                metaView.setTypeface(Typeface.DEFAULT_BOLD);
            }
            head.addView(metaView, new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

            // Rychlé kopírování vpravo nahoře u každé zprávy.
            ImageButton copy = Ui.iconButton(ChatActivity.this, R.drawable.ic_copy,
                    getString(R.string.copy_message), outgoing ? 0xF2FFFFFF : Ui.TEXT2, 26, v ->
                            Ui.copy(ChatActivity.this, getString(R.string.copy_message), copyText(m)));
            copy.setPadding(Ui.dp(ChatActivity.this, 3), Ui.dp(ChatActivity.this, 3),
                    Ui.dp(ChatActivity.this, 2), Ui.dp(ChatActivity.this, 3));
            copy.setAlpha(0.75f);
            head.addView(copy);
            // Hlavička se roztáhne na šířku bubliny, takže kopírování zůstane
            // vpravo nahoře i u delších zpráv.
            bubble.addView(head, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

            if (m.replyTo != null && !m.replyTo.isEmpty()) {
                Message q = quoted(m.replyTo);
                String qa = q == null ? "" : (q.authorName == null ? "" : q.authorName + ": ");
                String qt = q == null ? getString(R.string.reply)
                        : com.otutom.notes.data.Db.preview(q);
                TextView quote = Ui.text(ChatActivity.this, "↪ " + qa + qt, 12,
                        outgoing ? 0xF2FFFFFF : Ui.TEXT2, false);
                quote.setEllipsize(TextUtils.TruncateAt.END);
                quote.setPadding(Ui.dp(ChatActivity.this, 6), Ui.dp(ChatActivity.this, 4),
                        Ui.dp(ChatActivity.this, 6), Ui.dp(ChatActivity.this, 4));
                quote.setBackground(Ui.round(outgoing ? 0x22FFFFFF : Ui.INPUT_BG,
                        Ui.dp(ChatActivity.this, 7)));
                if (q != null) quote.setOnClickListener(v -> scrollToMessage(q.id));
                LinearLayout.LayoutParams qlp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                qlp.topMargin = Ui.dp(ChatActivity.this, 5);
                bubble.addView(quote, qlp);
            }

            if (m.hasAttachment()) {
                bubble.addView(attachmentView(m, outgoing));
            }

            if (m.text != null && !m.text.isEmpty()) {
                TextView body = Ui.text(ChatActivity.this, m.text, 15,
                        outgoing ? Ui.WHITE : Ui.TEXT, false);
                body.setLineSpacing(Ui.dp(ChatActivity.this, 2), 1f);
                body.setGravity(Gravity.START);
                Ui.linkify(body, outgoing);
                LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT,
                        ViewGroup.LayoutParams.WRAP_CONTENT);
                blp.topMargin = Ui.dp(ChatActivity.this, 4);
                bubble.addView(body, blp);
            }

            List<String> tags = tagMap.get(m.id);
            if (tags != null && !tags.isEmpty()) {
                HorizontalScrollView hs = new HorizontalScrollView(ChatActivity.this);
                hs.setHorizontalScrollBarEnabled(false);
                LinearLayout chips = Ui.linear(ChatActivity.this, LinearLayout.HORIZONTAL);
                for (String tag : tags) {
                    TextView chip = Ui.chip(ChatActivity.this, tag, outgoing);
                    chip.setOnClickListener(v -> {
                        Intent i = new Intent(ChatActivity.this, SearchActivity.class);
                        if (group) i.putExtra(SearchActivity.EXTRA_GROUP, convId);
                        else i.putExtra(SearchActivity.EXTRA_PEER, convId);
                        i.putExtra(SearchActivity.EXTRA_TAG, tag);
                        startActivity(i);
                    });
                    LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(
                            ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                    clp.rightMargin = Ui.dp(ChatActivity.this, 4);
                    chips.addView(chip, clp);
                }
                hs.addView(chips);
                LinearLayout.LayoutParams hlp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                hlp.topMargin = Ui.dp(ChatActivity.this, 5);
                bubble.addView(hs, hlp);
            }

            Engine.TransferProgress progress = engine.transferProgress(m.id);
            if (progress != null) {
                LinearLayout prow = Ui.linear(ChatActivity.this, LinearLayout.HORIZONTAL);
                prow.setGravity(Gravity.CENTER_VERTICAL);
                ProgressBar bar = new ProgressBar(ChatActivity.this, null,
                        android.R.attr.progressBarStyleHorizontal);
                bar.setMax(1000);
                bar.setProgress((int) Math.max(0, Math.min(1000,
                        1000L * progress.done / Math.max(1L, progress.total))));
                bar.setProgressTintList(ColorStateList.valueOf(
                        outgoing ? Ui.WHITE : Ui.GREEN));
                bar.setProgressBackgroundTintList(ColorStateList.valueOf(
                        outgoing ? 0x33FFFFFF : Ui.DIVIDER));
                LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                        0, Ui.dp(ChatActivity.this, 14), 1f);
                blp.rightMargin = Ui.dp(ChatActivity.this, 8);
                prow.addView(bar, blp);
                String label = getString(progress.incoming
                        ? R.string.downloading_percent : R.string.uploading_percent,
                        progress.percent());
                if (progress.transport != null && !progress.transport.isEmpty()) {
                    label += " · " + transportLabel(progress.transport);
                }
                prow.addView(Ui.text(ChatActivity.this, label, 10,
                        outgoing ? 0xF2FFFFFF : Ui.TEXT2, false));
                LinearLayout.LayoutParams plp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT,
                        ViewGroup.LayoutParams.WRAP_CONTENT);
                plp.topMargin = Ui.dp(ChatActivity.this, 6);
                bubble.addView(prow, plp);
            }

            if (outgoing) {
                boolean delivered = m.state == Protocol.STATE_DELIVERED
                        || m.state == Protocol.STATE_DELIVERED_BT;
                // Jedna fajvka = odesláno, dvě = potvrzené doručení
                // (ve skupině až od všech členů).
                int ticks = delivered ? 2 : m.state == Protocol.STATE_SENT ? 1 : 0;
                String state;
                if (m.state == Protocol.STATE_DELIVERED_BT) {
                    state = getString(R.string.delivered_bt);
                } else if (m.state == Protocol.STATE_DELIVERED) {
                    state = getString(group ? R.string.delivered_all : R.string.delivered);
                } else if (m.state == Protocol.STATE_SENT) {
                    state = getString(R.string.sent_state);
                } else if (m.state == Protocol.STATE_QUEUED) {
                    state = getString(R.string.queued);
                } else if (m.state == Protocol.STATE_FAILED) {
                    state = getString(R.string.send_failed);
                } else {
                    state = "";
                }
                if (!state.isEmpty()) {
                    if (!group && m.state == Protocol.STATE_SENT) {
                        com.otutom.notes.net.Connection c = engine.connection(convId);
                        if (c != null && c.transport != null) state += " · " + transportLabel(c.transport);
                    }
                    LinearLayout srow = Ui.linear(ChatActivity.this, LinearLayout.HORIZONTAL);
                    srow.setGravity(Gravity.END | Gravity.CENTER_VERTICAL);
                    if (m.state == Protocol.STATE_QUEUED) {
                        ProgressBar spin = new ProgressBar(ChatActivity.this);
                        spin.setIndeterminate(true);
                        spin.setIndeterminateTintList(ColorStateList.valueOf(0xAAFFFFFF));
                        LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(
                                Ui.dp(ChatActivity.this, 14), Ui.dp(ChatActivity.this, 14));
                        slp.rightMargin = Ui.dp(ChatActivity.this, 4);
                        srow.addView(spin, slp);
                    }
                    if (ticks > 0) {
                        int tint = delivered ? 0xFFFFFFFF : 0xAAFFFFFF;
                        for (int t = 0; t < ticks; t++) {
                            ImageView tick = new ImageView(ChatActivity.this);
                            tick.setImageResource(R.drawable.ic_check);
                            tick.setImageTintList(ColorStateList.valueOf(tint));
                            LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(
                                    Ui.dp(ChatActivity.this, 13), Ui.dp(ChatActivity.this, 13));
                            if (t == ticks - 1) tlp.rightMargin = Ui.dp(ChatActivity.this, 4);
                            srow.addView(tick, tlp);
                        }
                    }
                    srow.addView(Ui.text(ChatActivity.this, state, 10, 0xAAFFFFFF, false));
                    LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(
                            ViewGroup.LayoutParams.MATCH_PARENT,
                            ViewGroup.LayoutParams.WRAP_CONTENT);
                    slp.topMargin = Ui.dp(ChatActivity.this, 2);
                    bubble.addView(srow, slp);
                }
            }

            bubble.setOnLongClickListener(v -> {
                messageMenu(m);
                return true;
            });
            LinearLayout.LayoutParams outerBubbleLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    ViewGroup.LayoutParams.WRAP_CONTENT);
            outer.addView(bubble, outerBubbleLp);
            if (!selecting) return outer;
            // Ve výběru zachytí řádek všechny dotyky: klepnutí zprávu označí/odznačí.
            SelectFrame frame = new SelectFrame(ChatActivity.this);
            frame.addView(outer);
            boolean on = selected.containsKey(m.id);
            frame.setBackgroundColor(on ? 0x557CB342 : 0x00000000);
            frame.setOnClickListener(v -> toggleSelected(m));
            frame.setOnLongClickListener(v -> {
                toggleSelected(m);
                return true;
            });
            return frame;
        }

        private View attachmentView(Message m, boolean outgoing) {
            LinearLayout box = Ui.linear(ChatActivity.this, LinearLayout.VERTICAL);
            LinearLayout.LayoutParams boxLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    ViewGroup.LayoutParams.WRAP_CONTENT);
            boxLp.topMargin = Ui.dp(ChatActivity.this, 4);
            box.setLayoutParams(boxLp);

            boolean available = m.attachmentPath != null
                    && AttachmentStore.exists(ChatActivity.this, m.attachmentId);
            if (m.isImage() && available) {
                Bitmap bmp = AttachmentStore.thumbnail(ChatActivity.this, m.attachmentId, 700);
                if (bmp != null) {
                    ImageView iv = new ImageView(ChatActivity.this);
                    iv.setImageBitmap(bmp);
                    iv.setAdjustViewBounds(true);
                    iv.setScaleType(ImageView.ScaleType.FIT_CENTER);
                    iv.setMaxHeight(Ui.dp(ChatActivity.this, 320));
                    int maxW = Math.max(Ui.dp(ChatActivity.this, 180),
                            getResources().getDisplayMetrics().widthPixels
                                    - Ui.dp(ChatActivity.this, 48));
                    iv.setMaxWidth(maxW);
                    iv.setBackgroundColor(Ui.INPUT_BG);
                    iv.setOnClickListener(v -> openImageViewer(m));
                    iv.setOnLongClickListener(v -> {
                        messageMenu(m);
                        return true;
                    });
                    // Vpravo dole Sdílet a Stáhnout.
                    FrameLayout frame = new FrameLayout(ChatActivity.this);
                    frame.addView(iv, new FrameLayout.LayoutParams(
                            ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));
                    LinearLayout tools = Ui.linear(ChatActivity.this, LinearLayout.HORIZONTAL);
                    tools.addView(imageTool(R.drawable.ic_share, R.string.share, v ->
                            AttachmentStore.share(ChatActivity.this, m.attachmentId,
                                    m.attachmentName, m.attachmentMime)));
                    tools.addView(imageTool(R.drawable.ic_download, R.string.download, v ->
                            AttachmentStore.saveToDownloads(ChatActivity.this, m.attachmentId,
                                    m.attachmentName, m.attachmentMime)));
                    FrameLayout.LayoutParams tlp = new FrameLayout.LayoutParams(
                            ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT,
                            Gravity.END | Gravity.BOTTOM);
                    tlp.setMargins(0, 0, Ui.dp(ChatActivity.this, 6), Ui.dp(ChatActivity.this, 6));
                    frame.addView(tools, tlp);
                    box.addView(frame);
                    return box;
                }
            }
            LinearLayout row = Ui.linear(ChatActivity.this, LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(Ui.dp(ChatActivity.this, 8), Ui.dp(ChatActivity.this, 8),
                    Ui.dp(ChatActivity.this, 8), Ui.dp(ChatActivity.this, 8));
            row.setBackground(Ui.round(outgoing ? 0x22FFFFFF : Ui.INPUT_BG,
                    Ui.dp(ChatActivity.this, 9)));
            ImageView icon = new ImageView(ChatActivity.this);
            icon.setImageResource(available ? R.drawable.ic_file : R.drawable.ic_download);
            icon.setColorFilter(outgoing ? Ui.WHITE : Ui.TEXT2);
            row.addView(icon, new LinearLayout.LayoutParams(
                    Ui.dp(ChatActivity.this, 24), Ui.dp(ChatActivity.this, 24)));
            LinearLayout col = Ui.linear(ChatActivity.this, LinearLayout.VERTICAL);
            TextView name = Ui.text(ChatActivity.this,
                    m.attachmentName == null ? getString(R.string.attach_file) : m.attachmentName,
                    13, outgoing ? Ui.WHITE : Ui.TEXT, true);
            name.setSingleLine(true);
            name.setEllipsize(TextUtils.TruncateAt.END);
            name.setMaxWidth(Ui.dp(ChatActivity.this, 220));
            col.addView(name);
            boolean pluginFile = m.attachmentName != null
                    && m.attachmentName.endsWith(com.otutom.notes.plugin.PluginPackage.EXTENSION);
            String sub = available ? getString(pluginFile ? R.string.plugin_install_attachment : R.string.open_attachment)
                    : AttachmentStore.humanSize(m.attachmentSize) + " · " + getString(R.string.download_attachment);
            col.addView(Ui.text(ChatActivity.this, sub, 11,
                    outgoing ? 0xF2FFFFFF : Ui.TEXT2, false));
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            clp.leftMargin = Ui.dp(ChatActivity.this, 8);
            row.addView(col, clp);
            row.setOnClickListener(v -> {
                if (available && pluginFile) PluginSettings.installFromChat(ChatActivity.this,
                        AttachmentStore.fileFor(ChatActivity.this, m.attachmentId));
                else if (available) AttachmentStore.open(ChatActivity.this, m);
                else engine.downloadAttachment(m);
            });
            row.setOnLongClickListener(v -> {
                messageMenu(m);
                return true;
            });
            box.addView(row);
            return box;
        }
    }

    /** Řádek ve výběru: dotyky nepouští k bublině, přílohám ani citacím. */
    private static final class SelectFrame extends android.widget.FrameLayout {
        SelectFrame(android.content.Context ctx) {
            super(ctx);
        }

        @Override
        public boolean onInterceptTouchEvent(android.view.MotionEvent ev) {
            return true;
        }
    }

    @Override
    public void onBus(String event, Object data) {
        if (Bus.REFRESH.equals(event)) {
            if (!group && contact != null) {
                Contact now = app.db.getContact(convId);
                if (now != null && now.status != contact.status) {
                    recreate(); // odebráno / znovu spárováno
                    return;
                }
            }
            reload(false);
        } else if (Bus.MESSAGE.equals(event) && convKey.equals(data)) {
            app.db.markConversationRead(group, convId);
            // Dole u nejnovějších se odroluje na novou zprávu; kdo čte
            // starší historii, zůstane na místě.
            reload(false);
        } else if (Bus.TRANSFER.equals(event)) {
            if (data == null || convKey.equals(data)) {
                if (adapter != null) adapter.notifyDataSetChanged();
            }
        } else if (Bus.CONNECTION.equals(event)) {
            updateSubtitle();
        } else if (Bus.TOAST.equals(event) && data instanceof String) {
            Ui.toast(this, (String) data);
        }
    }
}
