package com.otutom.notes;

import android.content.Intent;
import android.os.Bundle;
import android.text.TextUtils;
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
import java.util.List;

import com.otutom.notes.core.Protocol;
import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Message;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.Ui;

/** Fronta odeslaných zpráv, které ještě čekají na spojení nebo selhaly. */
public final class QueueActivity extends BaseActivity implements Bus.Listener {
    public static final String EXTRA_GROUP = "group";
    public static final String EXTRA_PEER = "peer";

    private App app;
    private boolean group;
    private String convId;
    private String convName;
    private ListView list;
    private Ui.AppBar bar;
    private QueueAdapter adapter;
    private final List<Message> messages = new ArrayList<>();
    private String lastRevision;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        app = App.get(this);
        Intent intent = getIntent();
        group = intent.hasExtra(EXTRA_GROUP);
        if (group) {
            convId = intent.getStringExtra(EXTRA_GROUP);
            Group g = convId == null ? null : app.db.getGroup(convId);
            if (g == null) {
                finish();
                return;
            }
            convName = g.name;
        } else {
            convId = intent.getStringExtra(EXTRA_PEER);
            Contact c = convId == null ? null : app.db.getContact(convId);
            if (c == null) {
                finish();
                return;
            }
            convName = c.name;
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

        bar = Ui.appBar(this, R.drawable.ic_back, this::finish,
                getString(R.string.queue_title), convName);
        root.addView(bar.root);

        FrameLayout holder = new FrameLayout(this);
        list = new ListView(this);
        list.setBackgroundColor(Ui.BG);
        list.setDivider(null);
        list.setDividerHeight(0);
        list.setCacheColorHint(0);
        list.setClipToPadding(false);
        list.setPadding(0, Ui.dp(this, 6), 0, Ui.dp(this, 24));
        adapter = new QueueAdapter();
        list.setAdapter(adapter);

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

        holder.addView(list, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        holder.addView(empty, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        list.setEmptyView(empty);

        root.addView(holder, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        setContentView(root);
    }

    private void load() {
        messages.clear();
        messages.addAll(QueueRows.withTransfers(app, app.db.getOutgoingQueue(group, convId, 300),
                convKey()));
        if (adapter != null) adapter.notifyDataSetChanged();
        lastRevision = app.db.conversationRevision(group, convId);
        updateSubtitle();
    }

    /** Klíč konverzace stejný jako Message.conversationKey(). */
    private String convKey() {
        return (group ? "g:" : "c:") + convId;
    }

    private void updateSubtitle() {
        if (bar == null) return;
        int waiting = 0;
        for (Message m : messages) {
            if (m.state == Protocol.STATE_QUEUED || m.state == Protocol.STATE_FAILED) waiting++;
        }
        String sub = waiting > 0 ? getString(R.string.queue_message_count, waiting)
                : getString(R.string.queue_empty);
        bar.setTitle(getString(R.string.queue_title), convName + " · " + sub);
    }

    private void retry(Message m) {
        app.engine.retryMessage(m.id);
        Ui.toast(this, getString(R.string.queue_retry_done));
        load();
    }

    private void delete(Message m) {
        Dialogs.confirm(this, getString(R.string.delete_message),
                getString(R.string.queue_delete_q), getString(R.string.delete), () -> {
                    app.engine.deleteMessageEverywhere(m);
                    load();
                });
    }

    @Override
    public void onBus(String event, Object data) {
        if (Bus.REFRESH.equals(event)) {
            load();
        } else if (Bus.TOAST.equals(event) && data instanceof String) {
            Ui.toast(this, (String) data);
        } else if (Bus.TRANSFER.equals(event)) {
            load();
        }
    }

    @Override
    protected void onTick() {
        String rev = app.db.conversationRevision(group, convId);
        if (!rev.equals(lastRevision)) {
            lastRevision = rev;
            load();
        }
    }

    private final class QueueAdapter extends BaseAdapter {
        @Override public int getCount() { return messages.size(); }
        @Override public Object getItem(int position) { return messages.get(position); }
        @Override public long getItemId(int position) { return position; }

        @Override
        public View getView(int position, View convertView, ViewGroup parent) {
            Message m = messages.get(position);
            LinearLayout card = Ui.linear(QueueActivity.this, LinearLayout.HORIZONTAL);
            card.setGravity(Gravity.CENTER_VERTICAL);
            card.setPadding(Ui.dp(QueueActivity.this, 14), Ui.dp(QueueActivity.this, 10),
                    Ui.dp(QueueActivity.this, 4), Ui.dp(QueueActivity.this, 10));
            card.setBackgroundColor(Ui.CARD);

            LinearLayout col = Ui.linear(QueueActivity.this, LinearLayout.VERTICAL);
            LinearLayout head = Ui.linear(QueueActivity.this, LinearLayout.HORIZONTAL);
            head.setGravity(Gravity.CENTER_VERTICAL);
            int stateColor = m.state == Protocol.STATE_FAILED ? Ui.DANGER
                    : m.state == Protocol.STATE_QUEUED ? Ui.WARN : Ui.GREEN_DARK;
            boolean sending = QueueRows.transferring(app, m);
            if (sending) stateColor = Ui.SENT;
            String state = sending ? getString(R.string.queue_transfer)
                    : m.state == Protocol.STATE_FAILED ? getString(R.string.queue_failed)
                    : m.state == Protocol.STATE_QUEUED ? getString(R.string.queue_waiting)
                    : getString(R.string.sent_state);
            TextView stateView = Ui.text(QueueActivity.this, state, 12, stateColor, true);
            head.addView(stateView);
            TextView time = Ui.text(QueueActivity.this, " · " + Ui.dateTime(m.timestamp), 11,
                    Ui.TEXT2, false);
            head.addView(time);
            col.addView(head);

            String preview = com.otutom.notes.data.Db.preview(m);
            if (preview == null || preview.trim().isEmpty()) preview = getString(R.string.attach_file);
            TextView body = Ui.text(QueueActivity.this, preview, 14, Ui.TEXT, false);
            body.setMaxLines(3);
            body.setEllipsize(TextUtils.TruncateAt.END);
            body.setPadding(0, Ui.dp(QueueActivity.this, 3), 0, 0);
            col.addView(body);

            QueueRows.addDetails(QueueActivity.this, app, col, m);
            if (m.attachmentName != null && !m.attachmentName.isEmpty()) {
                TextView att = Ui.text(QueueActivity.this, "📎 " + m.attachmentName, 11,
                        Ui.TEXT2, false);
                att.setSingleLine(true);
                att.setEllipsize(TextUtils.TruncateAt.END);
                att.setPadding(0, Ui.dp(QueueActivity.this, 2), 0, 0);
                col.addView(att);
            }

            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            card.addView(col, clp);

            ImageView retry = Ui.iconButton(QueueActivity.this, R.drawable.ic_send,
                    getString(R.string.queue_retry), Ui.GREEN_DARK, 40, v -> retry(m));
            retry.setAlpha(0.85f);
            card.addView(retry);
            ImageView trash = Ui.iconButton(QueueActivity.this, R.drawable.ic_trash,
                    getString(R.string.delete), Ui.TEXT2, 40, v -> delete(m));
            card.addView(trash);
            return card;
        }
    }
}
