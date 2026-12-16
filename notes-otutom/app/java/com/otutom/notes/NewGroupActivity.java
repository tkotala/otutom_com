package com.otutom.notes;

import android.app.Activity;
import android.content.Intent;
import android.os.Bundle;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.List;

import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.net.Engine;
import com.otutom.notes.ui.Ui;

/** Vytvoření nové skupiny (fóra) a výběr prvních členů. */
public final class NewGroupActivity extends BaseActivity {
    private App app;
    private Engine engine;
    private EditText name;
    private final List<String> selected = new ArrayList<>();
    private Button create;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        app = App.get(this);
        engine = app.engine;
        buildUi();
    }

    private void buildUi() {
        LinearLayout root = Ui.linear(this, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);
        Ui.AppBar bar = Ui.appBar(this, R.drawable.ic_back, this::finish,
                getString(R.string.new_group), null);
        root.addView(bar.root);

        ScrollView scroll = new ScrollView(this);
        LinearLayout box = Ui.linear(this, LinearLayout.VERTICAL);
        box.setPadding(Ui.dp(this, 14), Ui.dp(this, 8), Ui.dp(this, 14), Ui.dp(this, 24));

        LinearLayout nameCard = Ui.card(this);
        nameCard.addView(Ui.text(this, getString(R.string.group_name), 15, Ui.TEXT, true));
        name = Ui.singleLineInput(this, getString(R.string.group_name_hint));
        LinearLayout.LayoutParams nlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        nlp.topMargin = Ui.dp(this, 8);
        nameCard.addView(name, nlp);
        TextView note = Ui.text(this, getString(R.string.no_groups_hint), 12, Ui.TEXT2, false);
        note.setPadding(0, Ui.dp(this, 8), 0, 0);
        note.setLineSpacing(Ui.dp(this, 2), 1f);
        nameCard.addView(note);
        box.addView(nameCard);

        box.addView(Ui.section(this, getString(R.string.group_members)));
        LinearLayout contactsCard = Ui.card(this);
        List<Contact> contacts = app.db.getContacts();
        if (contacts.isEmpty()) {
            contactsCard.addView(Ui.text(this, getString(R.string.no_contacts_for_group),
                    13, Ui.TEXT2, false));
        } else {
            for (Contact c : contacts) {
                LinearLayout row = Ui.linear(this, LinearLayout.HORIZONTAL);
                row.setGravity(Gravity.CENTER_VERTICAL);
                row.setPadding(0, Ui.dp(this, 7), 0, Ui.dp(this, 7));
                row.setBackground(Ui.selectableRow(this));
                row.addView(Ui.avatar(this, c.name, 40));
                TextView n = Ui.text(this, c.name, 15, Ui.TEXT, false);
                LinearLayout.LayoutParams nlp2 = new LinearLayout.LayoutParams(0,
                        ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                nlp2.leftMargin = Ui.dp(this, 10);
                row.addView(n, nlp2);
                CheckBox cb = new CheckBox(this);
                cb.setChecked(false);
                cb.setOnCheckedChangeListener((b, checked) -> {
                    if (checked && !selected.contains(c.id)) selected.add(c.id);
                    else if (!checked) selected.remove(c.id);
                });
                row.addView(cb);
                row.setOnClickListener(v -> cb.setChecked(!cb.isChecked()));
                contactsCard.addView(row);
            }
        }
        box.addView(contactsCard);

        TextView hist = Ui.text(this, getString(R.string.group_history_note), 12, Ui.TEXT2, false);
        hist.setPadding(Ui.dp(this, 4), Ui.dp(this, 4), Ui.dp(this, 4), Ui.dp(this, 12));
        hist.setLineSpacing(Ui.dp(this, 2), 1f);
        box.addView(hist);

        create = Ui.button(this, getString(R.string.create_group), true);
        create.setAllCaps(false);
        LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        box.addView(create, clp);
        create.setOnClickListener(v -> createGroup());

        scroll.addView(box);
        root.addView(scroll, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        setContentView(root);
    }

    private void createGroup() {
        String n = name.getText().toString().trim();
        if (n.isEmpty()) {
            Ui.toast(this, getString(R.string.group_name));
            return;
        }
        try {
            Group g = engine.createGroup(n, selected);
            Intent i = new Intent(this, ChatActivity.class);
            i.putExtra(ChatActivity.EXTRA_GROUP, g.id);
            startActivity(i);
            finish();
        } catch (Throwable t) {
            Ui.toast(this, t.getMessage() == null ? getString(R.string.error) : t.getMessage());
        }
    }
}
