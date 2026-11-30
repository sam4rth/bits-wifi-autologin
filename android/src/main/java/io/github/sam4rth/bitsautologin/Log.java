package io.github.sam4rth.bitsautologin;

import android.content.Context;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileWriter;
import java.nio.charset.StandardCharsets;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;

/** Small log file in app storage (log.txt, capped at 200 KB), shareable from the app for troubleshooting. */
final class Log {
    private Log() {}

    private static File file(Context c) { return new File(c.getFilesDir(), "log.txt"); }

    static synchronized void write(Context c, String msg) {
        File f = file(c);
        if (f.length() > 200_000) { File old = new File(c.getFilesDir(), "log.old.txt"); old.delete(); f.renameTo(old); }
        try (FileWriter w = new FileWriter(f, true)) {
            w.write(new SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US).format(new Date()) + "  " + msg + "\n");
        } catch (Exception ignored) {}
        android.util.Log.i("BITSAutologin", msg);
    }

    static synchronized String read(Context c) {
        File f = file(c);
        byte[] b = new byte[(int) f.length()];
        try (FileInputStream in = new FileInputStream(f)) {
            int n = 0;
            while (n < b.length) { int r = in.read(b, n, b.length - n); if (r < 0) break; n += r; }
            return new String(b, 0, n, StandardCharsets.UTF_8);
        } catch (Exception e) { return ""; }
    }
}
