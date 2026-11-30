package io.github.sam4rth.bitsautologin;

import android.content.Context;
import android.net.Network;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.Callable;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;

/**
 * The Sophos captive portal (same protocol as the Windows app). Every request goes over the Wi-Fi network
 * explicitly: while the portal blocks internet, Android sends normal app traffic over mobile data instead.
 */
final class Portal {
    private Portal() {}

    static final String DEFAULT_BASE = "http://172.16.0.30:8090";
    // BITS blocks Microsoft's check site but not these; the portal answers them with its redirect page.
    private static final String[] PROBES = {"http://www.gstatic.com/generate_204", "http://cp.cloudflare.com/generate_204"};
    private static final ExecutorService pool = Executors.newCachedThreadPool();

    static String base(Context c) { return Store.prefs(c).getString("portal", DEFAULT_BASE); }

    private static String[] probes(Context c) {
        String p = Store.prefs(c).getString("probe", null);   // set only by debug builds, for the fake test portal
        return p != null ? new String[]{p} : PROBES;
    }

    /** Hard deadline: one hung request (DNS, a half-open socket) must never stall the checks. */
    private static <T> T within(long ms, T fallback, Callable<T> f) {
        Future<T> t = pool.submit(f);
        try { return t.get(ms, TimeUnit.MILLISECONDS); }
        catch (Exception e) { t.cancel(true); return fallback; }
    }

    private static final class Resp {
        final int code; final String body, location;
        Resp(int code, String body, String location) { this.code = code; this.body = body; this.location = location; }
    }

    private static Resp http(Network net, String url, String post) throws IOException {
        HttpURLConnection c = (HttpURLConnection) net.openConnection(new URL(url));
        try {
            c.setInstanceFollowRedirects(false);   // a captive-portal redirect means "not online"
            c.setUseCaches(false);
            c.setConnectTimeout(5000);
            c.setReadTimeout(5000);
            c.setRequestProperty("Connection", "close");   // a reused connection survives logout and hides it
            c.setRequestProperty("User-Agent", "Mozilla/5.0 (Linux; Android)");
            if (post != null) {
                c.setDoOutput(true);
                c.setRequestMethod("POST");
                c.setRequestProperty("Content-Type", "application/x-www-form-urlencoded");
                try (OutputStream o = c.getOutputStream()) { o.write(post.getBytes(StandardCharsets.UTF_8)); }
            }
            int code = c.getResponseCode();
            InputStream in = code >= 400 ? c.getErrorStream() : c.getInputStream();
            return new Resp(code, in == null ? "" : read(in), c.getHeaderField("Location"));
        } finally { c.disconnect(); }
    }

    static String read(InputStream in) throws IOException {
        try (InputStream i = in) {
            ByteArrayOutputStream b = new ByteArrayOutputStream();
            byte[] buf = new byte[8192];
            for (int n; (n = i.read(buf)) > 0 && b.size() < 1 << 20; ) b.write(buf, 0, n);
            return b.toString("UTF-8");
        }
    }

    static boolean internetOk(Context c, Network net) {
        for (String u : probes(c)) if (within(8000, false, () -> probe(c, net, u))) return true;
        return false;
    }

    private static boolean probe(Context c, Network net, String url) {
        try {
            Resp r = http(net, url, null);
            if (r.code == 204) return true;
            String found = Parse.portalFrom(r.location + " " + r.body);   // learn the login page if it ever moves
            if (found != null && !found.equals(base(c))) {
                Store.prefs(c).edit().putString("portal", found).apply();
                Log.write(c, "Login page found at " + found);
            }
            return false;
        } catch (Exception e) { return false; }
    }

    /** The Sophos page loads httpclient.js; checking for it avoids posting passwords to some other server. */
    static boolean reachable(Context c, Network net) {
        return within(8000, false, () -> {
            try { Resp r = http(net, base(c) + "/httpclient.html", null); return r.code == 200 && r.body.contains("httpclient.js"); }
            catch (Exception e) { return false; }
        });
    }

    /** false only when the portal says the session is gone (nack / login_again). */
    static boolean keepAlive(Context c, Network net, String user) {
        return within(8000, true, () -> {
            try {
                String ack = Parse.tag(http(net, base(c) + "/live?mode=192&username=" + enc(user.toLowerCase(java.util.Locale.ROOT)) + "&a=" + System.currentTimeMillis() + "&producttype=0", null).body, "ack");
                return !ack.equals("nack") && !ack.equals("login_again");
            } catch (Exception e) { return true; }   // unreachable is handled by the internet check, not here
        });
    }

    /** null on success, else the portal's message. Throws if the login page can't be reached. */
    static String login(Context c, Network net, String user, String pass) throws IOException {
        String body = "mode=191&username=" + enc(user) + "&password=" + enc(pass) + "&a=" + System.currentTimeMillis() + "&producttype=0";
        String xml = http(net, base(c) + "/login.xml", body).body;
        String msg = Parse.tag(xml, "message").replace("{username}", user);
        return Parse.tag(xml, "status").equals("LIVE") ? null : (msg.isEmpty() ? "Login rejected" : msg);
    }

    private static String enc(String s) {
        try { return URLEncoder.encode(s, "UTF-8").replace("+", "%20"); } catch (Exception e) { throw new RuntimeException(e); }
    }
}
