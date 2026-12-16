package com.otutom.notes.ui;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.Typeface;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import com.otutom.notes.LogStore;
import com.otutom.notes.R;
import com.otutom.notes.net.Engine;

/** Zobrazení a sdílení pozvánky s QR kódem (oboustranná výměna klíčů). */
public final class InviteDialogs {
    private InviteDialogs() {}

    /** První krok: náš QR s veřejným klíčem a jednorázovým tokenem. */
    public static void show(Activity a, Engine engine) {
        String code;
        try {
            code = engine.createInvite();
        } catch (Throwable t) {
            LogStore.warn("Notes OtuTom", "vytvoření pozvánky", t);
            Ui.toast(a, a.getString(R.string.error) + ": " + t.getMessage());
            return;
        }
        showQr(a, a.getString(R.string.qr_title), code,
                a.getString(R.string.my_invite_hint));
    }

    /** Druhý krok: odpověď na naskenovanou pozvánku protějšku. */
    public static void showResponse(Activity a, Engine engine, byte[] inviteToken) {
        showResponse(a, engine, inviteToken, false);
    }

    /** Stejné jako {@link #showResponse}, ale po zavření ukončí obrazovku. */
    public static void showResponseAndFinish(Activity a, Engine engine, byte[] inviteToken) {
        showResponse(a, engine, inviteToken, true);
    }

    private static void showResponse(Activity a, Engine engine, byte[] inviteToken,
                                     boolean finishOnClose) {
        String code;
        try {
            code = engine.createResponseInvite(inviteToken);
        } catch (Throwable t) {
            LogStore.warn("Notes OtuTom", "odpověď na pozvánku", t);
            Ui.toast(a, a.getString(R.string.error) + ": " + t.getMessage());
            if (finishOnClose && !a.isFinishing()) a.finish();
            return;
        }
        showQr(a, a.getString(R.string.qr_response_title), code,
                a.getString(R.string.qr_response_hint), finishOnClose);
    }

    private static void showQr(Activity a, String title, String code, String hint) {
        showQr(a, title, code, hint, false);
    }

    private static void showQr(Activity a, String title, String code, String hint,
                               boolean finishOnClose) {
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 24);
        box.setPadding(pad, Ui.dp(a, 8), pad, Ui.dp(a, 4));
        box.setGravity(Gravity.CENTER_HORIZONTAL);

        int widthPx = a.getResources().getDisplayMetrics().widthPixels;
        int heightPx = a.getResources().getDisplayMetrics().heightPixels;
        int size = Math.min(Ui.dp(a, 260),
                (int) Math.min(widthPx * 0.68f, heightPx * 0.45f));
        size = Math.max(Ui.dp(a, 140), size);
        ImageView qr = new ImageView(a);
        qr.setScaleType(ImageView.ScaleType.FIT_CENTER);
        qr.setBackgroundColor(Ui.WHITE);
        int qp = Ui.dp(a, 8);
        qr.setPadding(qp, qp, qp, qp);
        LinearLayout.LayoutParams qlp = new LinearLayout.LayoutParams(size, size);
        qlp.bottomMargin = Ui.dp(a, 10);
        try {
            // Menší zařízení: bitmapu vygenerovat aspoň 480 px, ať jsou
            // moduly QR čitelné i po zmenšení do dialogu.
            Bitmap bmp = Qr.encode(code, Math.max(480, size));
            qr.setImageBitmap(bmp);
            box.addView(qr, qlp);
        } catch (Throwable t) {
            // Nikdy neskrývat příčinu: chyba se zapíše do protokolu a ukáže
            // se i v dialogu, aby se dala nahlásit.
            LogStore.warn("Notes OtuTom", "QR " + size + "px, " + code.length() + " znaků", t);
            String msg = t.getMessage() == null ? t.getClass().getSimpleName() : t.getMessage();
            TextView err = Ui.text(a, a.getString(R.string.qr_generate_failed, msg),
                    13, Ui.DANGER, false);
            err.setGravity(Gravity.CENTER);
            box.addView(err);
        }

        TextView codeView = Ui.text(a, code, 13, Ui.TEXT2, false);
        codeView.setTypeface(Typeface.MONOSPACE);
        codeView.setTextIsSelectable(true);
        codeView.setMaxLines(5);
        codeView.setEllipsize(android.text.TextUtils.TruncateAt.MIDDLE);
        LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        clp.bottomMargin = Ui.dp(a, 10);
        box.addView(codeView, clp);

        TextView hintView = Ui.text(a, hint, 13, Ui.TEXT2, false);
        hintView.setGravity(Gravity.CENTER);
        hintView.setLineSpacing(Ui.dp(a, 2), 1f);
        box.addView(hintView);

        LinearLayout buttons = Ui.linear(a, LinearLayout.HORIZONTAL);
        buttons.setPadding(0, Ui.dp(a, 12), 0, 0);
        Button share = Ui.button(a, a.getString(R.string.share_invite), true);
        Button copy = Ui.button(a, a.getString(R.string.copy), false);
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        blp.rightMargin = Ui.dp(a, 8);
        buttons.addView(share, blp);
        buttons.addView(copy, new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        box.addView(buttons);

        ScrollView scroll = new ScrollView(a);
        scroll.addView(box);
        Dialogs.Box dialog = new Dialogs.Builder(a)
                .setTitle(title)
                .setView(scroll)
                .setPositiveButton(R.string.close, null)
                .create();
        share.setOnClickListener(v -> share(a, code));
        copy.setOnClickListener(v -> Ui.copy(a, "Notes OtuTom", code));
        if (finishOnClose) {
            dialog.setOnDismissListener(d -> {
                if (!a.isFinishing()) a.finish();
            });
        }
        dialog.show();
    }

    public static void share(Activity a, String code) {
        Intent i = new Intent(Intent.ACTION_SEND);
        i.setType("text/plain");
        i.putExtra(Intent.EXTRA_TEXT, a.getString(R.string.invite_share_text, code));
        try {
            a.startActivity(Intent.createChooser(i, a.getString(R.string.share_invite)));
        } catch (Throwable t) {
            Ui.toast(a, a.getString(R.string.no_app_for_file));
        }
    }
}
