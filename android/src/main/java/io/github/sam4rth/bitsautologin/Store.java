package io.github.sam4rth.bitsautologin;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;

import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import java.util.ArrayList;
import java.util.List;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

/** Saved logins, passwords encrypted with an Android Keystore key that can't leave this phone. */
final class Store {
    private Store() {}

    static final class Account {
        final String user, pass, raw;   // pass is null if it can't be decrypted; raw is the stored ciphertext
        Account(String user, String pass, String raw) { this.user = user; this.pass = pass; this.raw = raw; }
    }

    private static final String KEY = "bits-autologin";

    static SharedPreferences prefs(Context c) { return c.getSharedPreferences("bits", Context.MODE_PRIVATE); }

    static synchronized List<Account> load(Context c) {
        List<Account> out = new ArrayList<>();
        for (String line : prefs(c).getString("accounts", "").split("\n")) {
            int t = line.indexOf('\t');
            if (t <= 0) continue;
            String raw = line.substring(t + 1), pass;
            try { pass = decrypt(raw); } catch (Exception e) { pass = null; }
            out.add(new Account(line.substring(0, t), pass, raw));
        }
        return out;
    }

    static synchronized void save(Context c, List<Account> list) {
        StringBuilder sb = new StringBuilder();
        for (Account a : list) {
            String raw = a.raw;
            if (raw == null) {
                try { raw = encrypt(a.pass); } catch (Exception e) { throw new RuntimeException("Couldn't encrypt the password", e); }
            }
            sb.append(a.user).append('\t').append(raw).append('\n');
        }
        prefs(c).edit().putString("accounts", sb.toString()).commit();
    }

    private static SecretKey key() throws Exception {
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if (ks.containsAlias(KEY)) return ((KeyStore.SecretKeyEntry) ks.getEntry(KEY, null)).getSecretKey();
        KeyGenerator g = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
        g.init(new KeyGenParameterSpec.Builder(KEY, KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .build());
        return g.generateKey();
    }

    private static String encrypt(String s) throws Exception {
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.ENCRYPT_MODE, key());
        byte[] iv = c.getIV(), ct = c.doFinal(s.getBytes(StandardCharsets.UTF_8));
        byte[] all = new byte[iv.length + ct.length];
        System.arraycopy(iv, 0, all, 0, iv.length);
        System.arraycopy(ct, 0, all, iv.length, ct.length);
        return Base64.encodeToString(all, Base64.NO_WRAP);
    }

    private static String decrypt(String b64) throws Exception {
        byte[] all = Base64.decode(b64, Base64.NO_WRAP);
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.DECRYPT_MODE, key(), new GCMParameterSpec(128, all, 0, 12));
        return new String(c.doFinal(all, 12, all.length - 12), StandardCharsets.UTF_8);
    }
}
