package io.github.sam4rth.bitsautologin;

import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** Plain-Java helpers (no Android imports), so they can be checked on a PC: see android/test/ParseTest.java. */
final class Parse {
    private Parse() {}

    /** Text of the first {@code <tag>}, with or without CDATA, e.g. status LIVE from login.xml. "" if missing. */
    static String tag(String xml, String tag) {
        Matcher m = Pattern.compile("<" + tag + ">\\s*(?:<!\\[CDATA\\[)?(.*?)(?:\\]\\]>)?\\s*</" + tag + ">", Pattern.DOTALL).matcher(xml == null ? "" : xml);
        return m.find() ? m.group(1).trim() : "";
    }

    /** Login page base URL from a captive-portal redirect, only if it's on a private IPv4 address; else null. */
    static String portalFrom(String text) {
        Matcher m = Pattern.compile("(https?://(\\d+)\\.(\\d+)\\.(\\d+)\\.(\\d+)(?::\\d+)?)/httpclient\\.html", Pattern.CASE_INSENSITIVE).matcher(text == null ? "" : text);
        if (!m.find()) return null;
        int a = Integer.parseInt(m.group(2)), b = Integer.parseInt(m.group(3));
        // A hostile public Wi-Fi must not be able to redirect your password to a public server.
        boolean priv = a == 10 || (a == 172 && b >= 16 && b <= 31) || (a == 192 && b == 168);
        return priv ? m.group(1) : null;
    }

    /** "v1.2.0" style tag from the GitHub releases/latest JSON, without the v; null if missing. */
    static String releaseTag(String json) {
        Matcher m = Pattern.compile("\"tag_name\"\\s*:\\s*\"v?([0-9.]+)\"").matcher(json == null ? "" : json);
        return m.find() ? m.group(1) : null;
    }

    /** true if version a (like 1.2.0) is newer than b. */
    static boolean newer(String a, String b) {
        String[] x = a.split("\\."), y = b.split("\\.");
        for (int i = 0; i < Math.max(x.length, y.length); i++) {
            int p = i < x.length ? Integer.parseInt(x[i]) : 0, q = i < y.length ? Integer.parseInt(y[i]) : 0;
            if (p != q) return p > q;
        }
        return false;
    }
}
