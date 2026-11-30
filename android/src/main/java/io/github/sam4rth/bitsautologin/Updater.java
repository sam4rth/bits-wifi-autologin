package io.github.sam4rth.bitsautologin;

import android.content.Context;

import java.io.IOException;
import java.net.HttpURLConnection;
import java.net.URL;

/** Checks GitHub Releases for a newer version. Android can't silently update a sideloaded app, so this only tells the user. */
final class Updater {
    private Updater() {}

    static final String REPO = "sam4rth/bits-wifi-autologin";
    static final String APK_URL = "https://github.com/" + REPO + "/releases/latest/download/BITS-Autologin.apk";

    /** The newer version if the latest release has an Android download, else null. Throws when offline. */
    static String newerVersion(Context c) throws IOException {
        HttpURLConnection h = (HttpURLConnection) new URL("https://api.github.com/repos/" + REPO + "/releases/latest").openConnection();
        h.setConnectTimeout(10000);
        h.setReadTimeout(10000);
        h.setRequestProperty("User-Agent", "BITS-Autologin");
        String json;
        try { json = Portal.read(h.getInputStream()); } finally { h.disconnect(); }
        String tag = Parse.releaseTag(json);
        if (tag == null || !json.contains("/BITS-Autologin.apk\"")) return null;
        return Parse.newer(tag, version(c)) ? tag : null;
    }

    static String version(Context c) {
        try { return c.getPackageManager().getPackageInfo(c.getPackageName(), 0).versionName; } catch (Exception e) { return "0"; }
    }
}
