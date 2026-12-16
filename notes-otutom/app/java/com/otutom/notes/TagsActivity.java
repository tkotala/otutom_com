package com.otutom.notes;

import android.app.Activity;
import android.content.Intent;
import android.graphics.drawable.ColorDrawable;
import android.os.Bundle;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.BaseAdapter;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.ui.Ui;

/**
 * Samostatná obrazovka se štítky jednoho chatu. Řádky jsou oddělené linkou,
 * na konci každého je lupa, která otevře hledání filtrované tímto štítkem.
 */
public final class TagsActivity extends BaseActivity implements Bus.Listener {
    public static final String EXTRA_GROUP = "group";
    public static final String EXTRA_PEER = "peer";

    private App app;
    private boolean group;
    private String convId;
    private ListView list;
    private TagAdapter adapter;
    private final List<String> tags = new ArrayList<>();
    private LinkedHashMap<String, Integer> counts = new LinkedHashMap<>();
    private String lastRevision;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        app = App.get(this);
        Intent it = getIntent();
        String groupId = it.getStringExtra(EXTRA_GROUP);
        String peerId = it.getStringExtra(EXTRA_PEER);
        if (groupId != null) {
            group = true;
            convId = groupId;
        } else if (peerId != null) {
            group = false;
            convId = peerId;
        } else {
            finish();
            return;
        }
        buildUi();
        load();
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
        Group g = group ? app.db.getGroup(convId) : null;
        Contact ct = group ? null : app.db.getContact(convId);
        String name = g != null ? g.name : (ct == null ? null : ct.name);
        Ui.AppBar bar = Ui.appBar(this, R.drawable.ic_back, this::finish,
                getString(R.string.tags), name);
        root.addView(bar.root);

        FrameLayout holder = new FrameLayout(this);
        list = new ListView(this);
        list.setBackgroundColor(Ui.BG);
        list.setDivider(new ColorDrawable(Ui.DIVIDER));
        list.setDividerHeight(1);
        list.setCacheColorHint(0);
        adapter = new TagAdapter();
        list.setAdapter(adapter);
        holder.addView(list, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        LinearLayout empty = Ui.linear(this, LinearLayout.VERTICAL);
        empty.setGravity(Gravity.CENTER);
        empty.setPadding(Ui.dp(this, 32), Ui.dp(this, 24), Ui.dp(this, 32), Ui.dp(this, 24));
        ImageView icon = new ImageView(this);
        icon.setImageResource(R.drawable.ic_tag);
        icon.setColorFilter(Ui.TEXT2);
        empty.addView(icon, new LinearLayout.LayoutParams(
                Ui.dp(this, 48), Ui.dp(this, 48)));
        TextView title = Ui.text(this, getString(R.string.tags_empty), 17, Ui.TEXT, true);
        title.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        tlp.topMargin = Ui.dp(this, 10);
        empty.addView(title, tlp);
        TextView hint = Ui.text(this, getString(R.string.tags_empty_hint), 13, Ui.TEXT2, false);
        hint.setGravity(Gravity.CENTER);
        hint.setLineSpacing(Ui.dp(this, 2), 1f);
        LinearLayout.LayoutParams hlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        hlp.topMargin = Ui.dp(this, 4);
        empty.addView(hint, hlp);
        holder.addView(empty, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        list.setEmptyView(empty);

        root.addView(holder, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        setContentView(root);
    }

    private void load() {
        counts = app.db.getConversationTagCounts(group, convId);
        tags.clear();
        tags.addAll(counts.keySet());
        if (adapter != null) adapter.notifyDataSetChanged();
        lastRevision = app.db.conversationRevision(group, convId);
    }

    @Override
    protected void onTick() {
        String rev = app.db.conversationRevision(group, convId);
        if (!rev.equals(lastRevision)) {
            lastRevision = rev;
            load();
        }
    }

    private void openSearch(String tag) {
        Intent i = new Intent(this, SearchActivity.class);
        if (group) i.putExtra(SearchActivity.EXTRA_GROUP, convId);
        else i.putExtra(SearchActivity.EXTRA_PEER, convId);
        i.putExtra(SearchActivity.EXTRA_TAG, tag);
        startActivity(i);
    }

    @Override
    public void onBus(String event, Object data) {
        if (Bus.REFRESH.equals(event)) {
            load();
        } else if (Bus.TOAST.equals(event) && data instanceof String) {
            Ui.toast(this, (String) data);
        }
    }

    private final class TagAdapter extends BaseAdapter {
        @Override public int getCount() { return tags.size(); }
        @Override public Object getItem(int position) { return tags.get(position); }
        @Override public long getItemId(int position) { return position; }

        @Override
        public View getView(int position, View convertView, ViewGroup parent) {
            final String tag = tags.get(position);
            Integer count = counts.get(tag);
            LinearLayout row = Ui.linear(TagsActivity.this, LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(Ui.dp(TagsActivity.this, 16), Ui.dp(TagsActivity.this, 12),
                    Ui.dp(TagsActivity.this, 6), Ui.dp(TagsActivity.this, 12));
            row.setBackground(Ui.selectableRow(TagsActivity.this));

            ImageView icon = new ImageView(TagsActivity.this);
            icon.setImageResource(R.drawable.ic_tag);
            icon.setColorFilter(Ui.GREEN_DARK);
            row.addView(icon, new LinearLayout.LayoutParams(
                    Ui.dp(TagsActivity.this, 22), Ui.dp(TagsActivity.this, 22)));

            LinearLayout col = Ui.linear(TagsActivity.this, LinearLayout.VERTICAL);
            TextView name = Ui.text(TagsActivity.this, tag, 16, Ui.TEXT, true);
            name.setSingleLine(true);
            name.setEllipsize(android.text.TextUtils.TruncateAt.END);
            col.addView(name);
            col.addView(Ui.text(TagsActivity.this,
                    getString(R.string.tag_message_count, count == null ? 0 : count),
                    12, Ui.TEXT2, false));
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            clp.leftMargin = Ui.dp(TagsActivity.this, 12);
            row.addView(col, clp);

            row.addView(Ui.iconButton(TagsActivity.this, R.drawable.ic_search,
                    getString(R.string.search), Ui.GREEN_DARK, 44,
                    v -> openSearch(tag)));

            row.setOnClickListener(v -> openSearch(tag));
            return row;
        }
    }
}
