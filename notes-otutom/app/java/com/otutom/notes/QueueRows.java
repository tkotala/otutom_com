package com.otutom.notes;

import android.app.Activity;
import android.content.res.ColorStateList;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;

import com.otutom.notes.core.Protocol;
import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Member;
import com.otutom.notes.data.Message;
import com.otutom.notes.media.AttachmentStore;
import com.otutom.notes.net.Engine;
import com.otutom.notes.net.NetInfo;
import com.otutom.notes.ui.Ui;

/** Společné části Fronty (karta v hlavní obrazovce i Fronta konverzace). */
final class QueueRows {
    private QueueRows() {}

    /**
     * Ke zprávám ve frontě přidá odeslané zprávy, jejichž příloha se právě
     * přenáší (příjemce si ji stahuje po blocích). convKey null = všechny.
     */
    static List<Message> withTransfers(App app, List<Message> queued, String convKey) {
        Set<String> ids = new LinkedHashSet<>();
        for (Message m : queued) ids.add(m.id);
        List<Message> out = new ArrayList<>();
        for (Engine.TransferProgress p : app.engine.outgoingTransfers()) {
            if (!ids.add(p.messageId)) continue;
            Message m = app.db.getMessage(p.messageId);
            if (m == null) continue;
            if (convKey != null && !convKey.equals(m.conversationKey())) continue;
            out.add(m);
        }
        out.addAll(queued);
        return out;
    }

    static boolean transferring(App app, Message m) {
        for (Engine.TransferProgress p : app.engine.outgoingTransfers()) {
            if (p.messageId.equals(m.id)) return true;
        }
        return false;
    }

    /** Řádek „Komu: …“ a pod ním průběh pro každého příjemce, kterému soubor právě jde. */
    static void addDetails(Activity a, App app, LinearLayout col, Message m) {
        String to;
        if (m.group && m.groupId != null) {
            Group g = app.db.getGroup(m.groupId);
            int n = 0;
            for (Member mem : app.db.getMembers(m.groupId)) {
                if (mem.status == Protocol.MEMBER_JOINED) n++;
            }
            to = a.getString(R.string.queue_to_group,
                    g == null ? a.getString(R.string.groups) : g.name, Math.max(0, n - 1));
        } else {
            to = a.getString(R.string.queue_to, peerName(app, m.peerId));
        }
        TextView toView = Ui.text(a, to, 13, Ui.TEXT2, false);
        toView.setPadding(0, Ui.dp(a, 3), 0, 0);
        col.addView(toView);

        for (Engine.TransferProgress p : app.engine.outgoingTransfers()) {
            if (!p.messageId.equals(m.id)) continue;
            LinearLayout row = Ui.linear(a, LinearLayout.VERTICAL);
            row.setPadding(0, Ui.dp(a, 6), 0, 0);
            String label = a.getString(R.string.queue_progress, p.percent(),
                    AttachmentStore.humanSize(p.done), AttachmentStore.humanSize(p.total));
            if (m.group) label = peerName(app, p.peerId) + " · " + label;
            row.addView(Ui.text(a, label, 13, Ui.TEXT, false));
            ProgressBar bar = new ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal);
            bar.setMax(1000);
            bar.setProgress((int) Math.max(0, Math.min(1000,
                    1000L * p.done / Math.max(1L, p.total))));
            bar.setProgressTintList(ColorStateList.valueOf(Ui.GREEN));
            bar.setProgressBackgroundTintList(ColorStateList.valueOf(Ui.DIVIDER));
            LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, Ui.dp(a, 12));
            blp.topMargin = Ui.dp(a, 2);
            row.addView(bar, blp);
            row.setGravity(Gravity.CENTER_VERTICAL);
            col.addView(row);
        }
    }

    private static String peerName(App app, String peerId) {
        if (peerId == null) return "";
        Contact c = app.db.getContact(peerId);
        return c == null ? NetInfo.shortId(peerId) : c.name;
    }
}
