package com.otutom.notes;

import android.app.Activity;
import android.content.Intent;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.Editable;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.EditText;
import android.widget.HorizontalScrollView;
import android.widget.ImageButton;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.BaseAdapter;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.List;

import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Message;
import com.otutom.notes.data.SearchResult;
import com.otutom.notes.net.NetInfo;
import com.otutom.notes.ui.Ui;

/** Fulltextové hledání v chatu (skupina i přímá zpráva) s filtrem štítků. */
public final class SearchActivity extends BaseActivity implements Bus.Listener {
    public static final String EXTRA_GROUP = "group";
    public static final String EXTRA_PEER = "peer";
    public static final String EXTRA_TAG = "tag";

    private App app;
    private String groupId;
    private String peerId;
    private String activeTag;
    private EditText query;
    private LinearLayout tagRow;
    private ListView list;
    private TextView empty;
    private ResultAdapter adapter;
    private final List<SearchResult> results = new ArrayList<>();
    private final Handler handler = new Handler(Looper.getMainLooper());
    private Runnable pending;
    private String lastRevision;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        app = App.get(this);
        Intent it = getIntent();
        groupId = it.getStringExtra(EXTRA_GROUP);
        peerId = it.getStringExtra(EXTRA_PEER);
        activeTag = it.getStringExtra(EXTRA_TAG);
        buildUi();
        search();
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

    private void buildUi() {
        LinearLayout root = Ui.linear(this, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);
        Group g = groupId == null ? null : app.db.getGroup(groupId);
        Contact ct = peerId == null ? null : app.db.getContact(peerId);
        String convName = g != null ? g.name : (ct == null ? null : ct.name);
        Ui.AppBar bar = Ui.appBar(this, R.drawable.ic_back, this::finish,
                getString(R.string.search), convName);
        root.addView(bar.root);

        LinearLayout searchBox = Ui.linear(this, LinearLayout.HORIZONTAL);
        searchBox.setBackgroundColor(Ui.CARD);
        searchBox.setGravity(Gravity.CENTER_VERTICAL);
        searchBox.setPadding(Ui.dp(this, 12), Ui.dp(this, 8), Ui.dp(this, 8), Ui.dp(this, 8));
        int hint = g != null ? R.string.search_group_hint
                : (peerId != null ? R.string.search_chat_hint : R.string.search_all_hint);
        query = Ui.input(this, getString(hint), android.text.InputType.TYPE_CLASS_TEXT);
        query.setSingleLine(true);
        query.setBackground(Ui.rounded(this, Ui.INPUT_BG, 0, 22, 0));
        query.setPadding(Ui.dp(this, 14), Ui.dp(this, 8), Ui.dp(this, 14), Ui.dp(this, 8));
        searchBox.addView(query, new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        ImageButton tagIcon = Ui.iconButton(this, R.drawable.ic_tag,
                getString(R.string.filter_tag), Ui.TEXT2, 44, null);
        tagIcon.setOnClickListener(v -> {
            if (tagRow.getVisibility() == android.view.View.VISIBLE) {
                tagRow.setVisibility(android.view.View.GONE);
            } else {
                tagRow.setVisibility(android.view.View.VISIBLE);
            }
        });
        searchBox.addView(tagIcon);
        root.addView(searchBox);

        tagRow = Ui.linear(this, LinearLayout.HORIZONTAL);
        tagRow.setBackgroundColor(Ui.CARD);
        tagRow.setPadding(Ui.dp(this, 10), 0, Ui.dp(this, 10), Ui.dp(this, 8));
        HorizontalScrollView hs = new HorizontalScrollView(this);
        hs.setHorizontalScrollBarEnabled(false);
        hs.addView(tagRow);
        hs.setBackgroundColor(Ui.CARD);
        root.addView(hs);
        buildTags();

        list = new ListView(this);
        list.setBackgroundColor(Ui.BG);
        list.setDivider(null);
        adapter = new ResultAdapter();
        list.setAdapter(adapter);
        list.setOnItemClickListener((parent, view, position, id) ->
                openMessage(results.get(position).message));
        root.addView(list, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        empty = Ui.text(this, getString(R.string.search_empty), 14, Ui.TEXT2, false);
        empty.setGravity(Gravity.CENTER);
        root.addView(empty, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, Ui.dp(this, 48)));
        setContentView(root);

        query.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int st, int c, int a) {}
            @Override public void onTextChanged(CharSequence s, int st, int b, int c) {}
            @Override
            public void afterTextChanged(Editable s) {
                schedule();
            }
        });
    }

    private void buildTags() {
        if (tagRow == null) return;
        tagRow.removeAllViews();
        List<String> tags;
        if (groupId != null) tags = app.db.getConversationTags(true, groupId);
        else if (peerId != null) tags = app.db.getConversationTags(false, peerId);
        else tags = app.db.getAllGroupTags();
        tagRow.addView(tagChip(getString(R.string.filter_all), activeTag == null, () -> {
            activeTag = null;
            buildTags();
            search();
        }));
        for (String t : tags) {
            final String tag = t;
            TextView chip = tagChip(t, activeTag != null && activeTag.equalsIgnoreCase(t), () -> {
                activeTag = tag;
                buildTags();
                search();
            });
            tagRow.addView(chip);
        }
    }

    private TextView tagChip(String label, boolean selected, Runnable click) {
        TextView chip = Ui.text(this, label, 13, selected ? Ui.WHITE : Ui.GREEN_DARK, selected);
        chip.setPadding(Ui.dp(this, 12), Ui.dp(this, 6), Ui.dp(this, 12), Ui.dp(this, 6));
        chip.setBackground(Ui.round(selected ? Ui.GREEN : Ui.GREEN_LIGHT, Ui.dp(this, 20)));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.rightMargin = Ui.dp(this, 6);
        chip.setLayoutParams(lp);
        chip.setOnClickListener(v -> click.run());
        return chip;
    }

    private void schedule() {
        if (pending != null) handler.removeCallbacks(pending);
        pending = this::search;
        handler.postDelayed(pending, 220);
    }

    /** Pořadí hledání – výsledek staršího dotazu se po novějším zahodí. */
    private volatile int searchGeneration;
    private long lastSearchStart;
    private static final java.util.concurrent.ExecutorService SEARCH =
            java.util.concurrent.Executors.newSingleThreadExecutor(r -> {
                Thread t = new Thread(r, "notesotutom-search");
                t.setDaemon(true);
                return t;
            });

    /**
     * Hledání prochází historii (kvůli diakritice v Javě), u dlouhé historie
     * to trvá – běží proto na pozadí, aby se psaní dotazu nezasekávalo.
     */
    private void search() {
        final String q = query == null ? "" : query.getText().toString().trim();
        final String tag = activeTag;
        final int gen = ++searchGeneration;
        lastRevision = app.db.uiRevision();
        lastSearchStart = android.os.SystemClock.uptimeMillis();
        // Starší hledání ve frontě nebo rozběhnuté se při novém dotazu ukončí –
        // rychlé psaní tak nehromadí průchody celou historií.
        java.util.function.BooleanSupplier stale = () -> gen != searchGeneration;
        SEARCH.execute(() -> {
            if (stale.getAsBoolean()) return;
            List<SearchResult> found;
            try {
                if (groupId != null) {
                    found = app.db.searchConversationMessages(true, groupId, q, tag, 300, stale);
                } else if (peerId != null) {
                    found = app.db.searchConversationMessages(false, peerId, q, tag, 300, stale);
                } else {
                    found = app.db.searchAllGroupMessages(q, tag, 300, stale);
                }
            } catch (Throwable t) {
                found = new java.util.ArrayList<>();
            }
            final List<SearchResult> res = found;
            runOnUiThread(() -> {
                if (gen != searchGeneration || isFinishing() || isDestroyed()) return;
                results.clear();
                results.addAll(res);
                if (adapter != null) adapter.notifyDataSetChanged();
                if (empty != null) {
                    empty.setVisibility(results.isEmpty() ? android.view.View.VISIBLE
                            : android.view.View.GONE);
                }
            });
        });
    }

    @Override
    protected void onTick() {
        String rev = app.db.uiRevision();
        // Při synchronizaci se databáze mění každou sekundu – výsledky se
        // obnoví nejvýš jednou za 5 s, ne nový průchod historií každou sekundu.
        if (!rev.equals(lastRevision)
                && android.os.SystemClock.uptimeMillis() - lastSearchStart >= 5000) {
            lastRevision = rev;
            buildTags();
            search();
        }
    }

    @Override
    public void onBus(String event, Object data) {
        if (Bus.REFRESH.equals(event)) {
            buildTags();
            search();
        } else if (Bus.TOAST.equals(event) && data instanceof String) {
            Ui.toast(this, (String) data);
        }
    }

    private void openMessage(Message m) {
        if (m == null) return;
        Intent i = new Intent(this, ChatActivity.class);
        if (m.group) {
            i.putExtra(ChatActivity.EXTRA_GROUP, m.groupId);
        } else {
            i.putExtra(ChatActivity.EXTRA_PEER, m.peerId);
        }
        i.putExtra(ChatActivity.EXTRA_SCROLL, m.id);
        startActivity(i);
    }

    private final class ResultAdapter extends BaseAdapter {
        @Override public int getCount() { return results.size(); }
        @Override public Object getItem(int position) { return results.get(position); }
        @Override public long getItemId(int position) { return position; }

        @Override
        public android.view.View getView(int position, android.view.View convertView, ViewGroup parent) {
            SearchResult r = results.get(position);
            LinearLayout card = Ui.linear(SearchActivity.this, LinearLayout.VERTICAL);
            card.setBackground(Ui.selectableRow(SearchActivity.this));
            card.setPadding(Ui.dp(SearchActivity.this, 14), Ui.dp(SearchActivity.this, 10),
                    Ui.dp(SearchActivity.this, 14), Ui.dp(SearchActivity.this, 10));
            card.setOnClickListener(v -> openMessage(r.message));

            LinearLayout top = Ui.linear(SearchActivity.this, LinearLayout.HORIZONTAL);
            top.setGravity(Gravity.CENTER_VERTICAL);
            TextView gname = Ui.text(SearchActivity.this, r.groupName, 13, Ui.GREEN_DARK, true);
            gname.setSingleLine(true);
            gname.setEllipsize(TextUtils.TruncateAt.END);
            top.addView(gname, new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            String author = r.message.authorName == null
                    ? NetInfo.shortId(r.message.authorId) : r.message.authorName;
            top.addView(Ui.text(SearchActivity.this, author + " · " + Ui.time(r.message.timestamp),
                    11, Ui.TEXT2, false));
            card.addView(top);

            String text = r.message.text;
            if ((text == null || text.trim().isEmpty()) && r.message.hasAttachment()) {
                text = "📎 " + (r.message.attachmentName == null
                        ? getString(R.string.attach_file) : r.message.attachmentName);
            }
            TextView body = Ui.text(SearchActivity.this, text == null ? "" : text, 14, Ui.TEXT, false);
            body.setMaxLines(3);
            body.setEllipsize(TextUtils.TruncateAt.END);
            body.setLineSpacing(Ui.dp(SearchActivity.this, 2), 1f);
            Ui.linkify(body, false);
            LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            blp.topMargin = Ui.dp(SearchActivity.this, 3);
            card.addView(body, blp);

            if (r.tags != null && !r.tags.isEmpty()) {
                LinearLayout chips = Ui.linear(SearchActivity.this, LinearLayout.HORIZONTAL);
                chips.setPadding(0, Ui.dp(SearchActivity.this, 5), 0, 0);
                int shown = 0;
                for (String t : r.tags) {
                    if (shown++ >= 4) break;
                    TextView chip = Ui.chip(SearchActivity.this, t, false);
                    LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(
                            ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                    clp.rightMargin = Ui.dp(SearchActivity.this, 4);
                    chips.addView(chip, clp);
                }
                card.addView(chips);
            }

            // Zřetelný proklik na původní zprávu – funguje i mimo odkazy v textu.
            LinearLayout openRow = Ui.linear(SearchActivity.this, LinearLayout.HORIZONTAL);
            openRow.setGravity(Gravity.END);
            openRow.setPadding(0, Ui.dp(SearchActivity.this, 4), 0, 0);
            TextView open = Ui.text(SearchActivity.this, "› " +
                    getString(R.string.search_open_in_chat), 12, Ui.GREEN_DARK, true);
            open.setPadding(Ui.dp(SearchActivity.this, 8), Ui.dp(SearchActivity.this, 4),
                    Ui.dp(SearchActivity.this, 8), Ui.dp(SearchActivity.this, 4));
            open.setBackground(Ui.selectableRow(SearchActivity.this));
            open.setOnClickListener(v -> openMessage(r.message));
            openRow.addView(open);
            card.addView(openRow);
            return card;
        }
    }
}
