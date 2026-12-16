package com.otutom.notes;

import android.content.Context;
import android.os.Build;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;
import android.util.Log;

import java.security.KeyPair;
import java.security.KeyStore;
import java.security.SecureRandom;
import java.security.interfaces.ECPrivateKey;
import java.security.interfaces.ECPublicKey;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

import com.otutom.notes.core.Crypto;

/** Identita zařízení; soukromý klíč je chráněný Android Keystorem, pokud to jde. */
public final class IdentityStore {
    private static final String TAG = "VatraIdentity";
    private static final String ALIAS = "vatra.identity.v1";
    private static volatile Identity cached;

    public static final class Identity {
        public final String id;
        public final byte[] pub;
        public final ECPrivateKey priv;
        public final ECPublicKey pubKey;
        public final String fingerprint;

        Identity(String id, byte[] pub, ECPrivateKey priv, ECPublicKey pubKey) {
            this.id = id;
            this.pub = pub;
            this.priv = priv;
            this.pubKey = pubKey;
            this.fingerprint = Crypto.fingerprint(pub);
        }
    }

    public static Identity get(Context ctx) {
        Identity i = cached;
        if (i != null) return i;
        synchronized (IdentityStore.class) {
            if (cached == null) cached = loadOrCreate(ctx.getApplicationContext());
            return cached;
        }
    }

    public static String defaultName() {
        String model = Build.MODEL == null ? "" : Build.MODEL.trim();
        if (model.isEmpty()) model = "Notes OtuTom";
        if (model.length() > 40) model = model.substring(0, 40);
        return model;
    }

    private static Identity loadOrCreate(Context ctx) {
        Prefs prefs = App.get(ctx).prefs;
        boolean stored = prefs.getIdentityId() != null && prefs.getIdentityPriv() != null
                && prefs.getIdentityPub() != null;
        if (stored) {
            // Uloženou identitu nikdy nepřepsat kvůli přechodné chybě
            // úložiště klíčů (dřív vznikla potichu nová identita a všechny
            // kontakty zařízení přestaly poznávat). Zkusit znovu; novou
            // vytvořit jen při trvalé ztrátě klíče a starou si schovat.
            Throwable last = null;
            for (int attempt = 0; attempt < 4; attempt++) {
                try {
                    Identity loaded = load(prefs);
                    if (loaded != null) return loaded;
                } catch (Throwable t) {
                    last = t;
                    Log.w(TAG, "Identitu nelze načíst (pokus " + (attempt + 1) + ")", t);
                }
                try { Thread.sleep(150L << attempt); } catch (InterruptedException e) { break; }
            }
            if (!keyPermanentlyLost(prefs, last)) {
                LogStore.warn(TAG, "identita dočasně nedostupná, nepřepisuji", last);
                throw new IllegalStateException("Identita je dočasně nedostupná", last);
            }
            LogStore.warn(TAG, "klíč identity trvale ztracen, zakládám novou (stará zálohována)", last);
            prefs.backupIdentity();
        }
        return create(prefs);
    }

    /** Trvalá ztráta: klíč v Keystore chybí nebo už uložená data nedešifruje. */
    private static boolean keyPermanentlyLost(Prefs prefs, Throwable t) {
        if (prefs.identityPlain()) return false; // bez Keystore – chyba je v datech, ne v klíči
        try {
            KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
            ks.load(null);
            if (!ks.containsAlias(ALIAS)) return true;
        } catch (Throwable e) {
            return false; // Keystore sám nejde – přechodná chyba
        }
        for (Throwable c = t; c != null; c = c.getCause()) {
            if (c instanceof javax.crypto.AEADBadTagException) return true;
            if (c instanceof android.security.keystore.KeyPermanentlyInvalidatedException) return true;
        }
        return false;
    }

    private static Identity load(Prefs prefs) throws Exception {
        String id = prefs.getIdentityId();
        String privEnc = prefs.getIdentityPriv();
        byte[] pub = prefs.getIdentityPub();
        if (id == null || privEnc == null || pub == null) return null;
        byte[] pkcs8 = unvault(privEnc, prefs.identityPlain());
        ECPrivateKey priv = Crypto.decodePrivate(pkcs8);
        ECPublicKey pubKey = Crypto.decodePublic(pub);
        String expect = Crypto.peerId(pub);
        if (!expect.equals(id)) {
            Log.w(TAG, "Uložené ID neodpovídá klíči, používám vypočtené.");
            id = expect;
        }
        // Ověření, že privátní a veřejný klíč patří k sobě.
        byte[] s1 = Crypto.sharedSecret(priv, pubKey);
        if (s1.length == 0) throw new IllegalStateException("key mismatch");
        return new Identity(id, pub, priv, pubKey);
    }

    private static Identity create(Prefs prefs) {
        try {
            KeyPair kp = Crypto.generateKeyPair();
            ECPublicKey pubKey = (ECPublicKey) kp.getPublic();
            ECPrivateKey priv = (ECPrivateKey) kp.getPrivate();
            byte[] pub = Crypto.encodePublic(pubKey);
            String id = Crypto.peerId(pub);
            boolean plain = false;
            String stored;
            try {
                stored = vault(kp.getPrivate().getEncoded());
            } catch (Throwable t) {
                Log.w(TAG, "Keystore nedostupný, ukládám klíč jen do privátního úložiště aplikace", t);
                stored = Base64.encodeToString(kp.getPrivate().getEncoded(), Base64.NO_WRAP);
                plain = true;
            }
            prefs.saveIdentity(id, pub, stored, plain);
            if (prefs.name().isEmpty()) {
                prefs.setName(defaultName());
            }
            return new Identity(id, pub, priv, pubKey);
        } catch (Throwable t) {
            throw new IllegalStateException("Nelze vytvořit identitu", t);
        }
    }

    private static String vault(byte[] plain) throws Exception {
        SecretKey key = getOrCreateKey();
        byte[] iv = new byte[12];
        new SecureRandom().nextBytes(iv);
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.ENCRYPT_MODE, key, new GCMParameterSpec(128, iv));
        byte[] ct = c.doFinal(plain);
        byte[] out = new byte[1 + iv.length + ct.length];
        out[0] = 1;
        System.arraycopy(iv, 0, out, 1, iv.length);
        System.arraycopy(ct, 0, out, 1 + iv.length, ct.length);
        return Base64.encodeToString(out, Base64.NO_WRAP);
    }

    private static byte[] unvault(String stored, boolean plain) throws Exception {
        if (plain) return Base64.decode(stored, Base64.NO_WRAP);
        byte[] all = Base64.decode(stored, Base64.NO_WRAP);
        if (all.length < 1 + 12 + 16 || all[0] != 1) throw new IllegalStateException("bad vault");
        byte[] iv = new byte[12];
        System.arraycopy(all, 1, iv, 0, 12);
        byte[] ct = new byte[all.length - 13];
        System.arraycopy(all, 13, ct, 0, ct.length);
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.DECRYPT_MODE, getOrCreateKey(), new GCMParameterSpec(128, iv));
        return c.doFinal(ct);
    }

    private static SecretKey getOrCreateKey() throws Exception {
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if (!ks.containsAlias(ALIAS)) {
            KeyGenerator kg = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
            KeyGenParameterSpec spec = new KeyGenParameterSpec.Builder(ALIAS,
                    KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .setKeySize(256)
                    .setRandomizedEncryptionRequired(true)
                    .build();
            kg.init(spec);
            kg.generateKey();
        }
        return (SecretKey) ks.getKey(ALIAS, null);
    }

    public static void resetCache() {
        cached = null;
    }
}
