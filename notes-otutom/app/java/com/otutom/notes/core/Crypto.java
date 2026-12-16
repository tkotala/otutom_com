package com.otutom.notes.core;

import java.math.BigInteger;
import java.nio.charset.StandardCharsets;
import java.security.AlgorithmParameters;
import java.security.KeyFactory;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.MessageDigest;
import java.security.PrivateKey;
import java.security.PublicKey;
import java.security.SecureRandom;
import java.security.Signature;
import java.security.interfaces.ECPrivateKey;
import java.security.interfaces.ECPublicKey;
import java.security.spec.ECGenParameterSpec;
import java.security.spec.ECParameterSpec;
import java.security.spec.ECPoint;
import java.security.spec.ECPublicKeySpec;
import java.security.spec.PKCS8EncodedKeySpec;
import java.util.Arrays;
import java.util.Base64;

import javax.crypto.Cipher;
import javax.crypto.KeyAgreement;
import javax.crypto.Mac;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/**
 * Kryptografie Vatra: ECDH P-256, AES-256-GCM, ECDSA P-256, HKDF-SHA256.
 * Třída záměrně nepoužívá Android API, aby šla testovat na JVM.
 */
public final class Crypto {
    public static final int PUB_LEN = 65;
    public static final int ID_LEN = 16;
    public static final int KEY_LEN = 32;
    public static final int NONCE_LEN = 12;
    public static final int TAG_BITS = 128;

    private static final SecureRandom RNG = new SecureRandom();
    private static volatile ECParameterSpec ecParams;

    private Crypto() {}

    public static ECParameterSpec ecParams() throws Exception {
        ECParameterSpec p = ecParams;
        if (p == null) {
            synchronized (Crypto.class) {
                if (ecParams == null) {
                    AlgorithmParameters ap = AlgorithmParameters.getInstance("EC");
                    ap.init(new ECGenParameterSpec("secp256r1"));
                    ecParams = ap.getParameterSpec(ECParameterSpec.class);
                }
                p = ecParams;
            }
        }
        return p;
    }

    public static KeyPair generateKeyPair() throws Exception {
        KeyPairGenerator g = KeyPairGenerator.getInstance("EC");
        g.initialize(new ECGenParameterSpec("secp256r1"), RNG);
        return g.generateKeyPair();
    }

    /** 65 bajtů: 0x04 || X (32) || Y (32), uncompressed point. */
    public static byte[] encodePublic(ECPublicKey key) {
        byte[] out = new byte[PUB_LEN];
        out[0] = 0x04;
        byte[] x = key.getW().getAffineX().toByteArray();
        byte[] y = key.getW().getAffineY().toByteArray();
        copyRight(x, out, 1, 32);
        copyRight(y, out, 33, 32);
        return out;
    }

    private static void copyRight(byte[] src, byte[] dst, int off, int len) {
        if (src.length >= len) {
            System.arraycopy(src, src.length - len, dst, off, len);
        } else {
            System.arraycopy(src, 0, dst, off + (len - src.length), src.length);
        }
    }

    public static ECPublicKey decodePublic(byte[] enc) throws Exception {
        if (enc == null || enc.length != PUB_LEN || enc[0] != 0x04) {
            throw new IllegalArgumentException("Neplatný veřejný klíč");
        }
        BigInteger x = new BigInteger(1, Arrays.copyOfRange(enc, 1, 33));
        BigInteger y = new BigInteger(1, Arrays.copyOfRange(enc, 33, 65));
        ECPublicKeySpec spec = new ECPublicKeySpec(new ECPoint(x, y), ecParams());
        return (ECPublicKey) KeyFactory.getInstance("EC").generatePublic(spec);
    }

    public static ECPrivateKey decodePrivate(byte[] pkcs8) throws Exception {
        PKCS8EncodedKeySpec spec = new PKCS8EncodedKeySpec(pkcs8);
        return (ECPrivateKey) KeyFactory.getInstance("EC").generatePrivate(spec);
    }

    public static byte[] sharedSecret(PrivateKey own, PublicKey peer) throws Exception {
        KeyAgreement ka = KeyAgreement.getInstance("ECDH");
        ka.init(own);
        ka.doPhase(peer, true);
        return ka.generateSecret();
    }

    public static byte[] sha256(byte[] data) {
        try {
            return MessageDigest.getInstance("SHA-256").digest(data);
        } catch (Exception e) {
            throw new IllegalStateException(e);
        }
    }

    public static byte[] hmac(byte[] key, byte[] data) {
        try {
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(key, "HmacSHA256"));
            return mac.doFinal(data);
        } catch (Exception e) {
            throw new IllegalStateException(e);
        }
    }

    /** HKDF-SHA256, výstup 32 bajtů. */
    public static byte[] hkdf(byte[] ikm, byte[] salt, byte[] info) {
        byte[] useSalt = (salt == null || salt.length == 0) ? new byte[32] : salt;
        byte[] prk = hmac(useSalt, ikm);
        byte[] t = new byte[info.length + 1];
        System.arraycopy(info, 0, t, 0, info.length);
        t[info.length] = 0x01;
        return hmac(prk, t);
    }

    public static byte[] aesGcmEncrypt(byte[] key, byte[] nonce, byte[] aad, byte[] plain) throws Exception {
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.ENCRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(TAG_BITS, nonce));
        if (aad != null && aad.length > 0) c.updateAAD(aad);
        return c.doFinal(plain);
    }

    public static byte[] aesGcmDecrypt(byte[] key, byte[] nonce, byte[] aad, byte[] cipherText) throws Exception {
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.DECRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(TAG_BITS, nonce));
        if (aad != null && aad.length > 0) c.updateAAD(aad);
        return c.doFinal(cipherText);
    }

    public static byte[] sign(ECPrivateKey key, byte[] data) throws Exception {
        Signature s = Signature.getInstance("SHA256withECDSA");
        s.initSign(key, RNG);
        s.update(data);
        return s.sign();
    }

    public static boolean verify(ECPublicKey key, byte[] data, byte[] sig) {
        if (sig == null || sig.length == 0) return false;
        try {
            Signature s = Signature.getInstance("SHA256withECDSA");
            s.initVerify(key);
            s.update(data);
            return s.verify(sig);
        } catch (Exception e) {
            return false;
        }
    }

    public static byte[] random(int len) {
        byte[] b = new byte[len];
        RNG.nextBytes(b);
        return b;
    }

    public static String peerId(byte[] pub) {
        byte[] h = sha256(pub);
        return hex(Arrays.copyOf(h, ID_LEN));
    }

    public static String fingerprint(byte[] pub) {
        byte[] h = sha256(pub);
        String hex = hex(h).toUpperCase();
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < hex.length(); i += 8) {
            if (i > 0) sb.append(' ');
            sb.append(hex, i, Math.min(i + 8, hex.length()));
        }
        return sb.toString();
    }

    public static String hex(byte[] b) {
        char[] out = new char[b.length * 2];
        final char[] digits = "0123456789abcdef".toCharArray();
        for (int i = 0; i < b.length; i++) {
            int v = b[i] & 0xFF;
            out[i * 2] = digits[v >>> 4];
            out[i * 2 + 1] = digits[v & 0x0F];
        }
        return new String(out);
    }

    public static byte[] unhex(String s) {
        if (s == null || (s.length() & 1) != 0) throw new IllegalArgumentException("hex");
        byte[] out = new byte[s.length() / 2];
        for (int i = 0; i < out.length; i++) {
            int hi = Character.digit(s.charAt(i * 2), 16);
            int lo = Character.digit(s.charAt(i * 2 + 1), 16);
            if (hi < 0 || lo < 0) throw new IllegalArgumentException("hex");
            out[i] = (byte) ((hi << 4) | lo);
        }
        return out;
    }

    public static String b64(byte[] b) {
        return Base64.getUrlEncoder().withoutPadding().encodeToString(b);
    }

    public static byte[] unb64(String s) {
        return Base64.getUrlDecoder().decode(s);
    }

    public static boolean same(byte[] a, byte[] b) {
        return MessageDigest.isEqual(a, b);
    }

    public static byte[] utf8(String s) {
        return s == null ? new byte[0] : s.getBytes(StandardCharsets.UTF_8);
    }

    public static String utf8(byte[] b) {
        return new String(b, StandardCharsets.UTF_8);
    }
}
