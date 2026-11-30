package io.github.sam4rth.bitsautologin;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.ServiceInfo;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.IBinder;
import android.os.Looper;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Runs all the time (foreground service with a quiet notification): whenever Wi-Fi is connected it checks every
 * 15 s, and logs in or back in on BITS Wi-Fi. Same logic as the Windows app's check loop.
 */
public final class AutologinService extends Service {
    static final int IDLE = 0, WORKING = 1, OK = 2, ERROR = 3;
    static volatile int level = IDLE;
    static volatile String status = "Starting…";
    static volatile String current;          // account the active session belongs to
    static volatile boolean loggedIn;
    static final Map<String, Long> badUntil = new ConcurrentHashMap<>();   // wrong password: skip for 24 h
    static volatile Runnable listener;       // the open app screen, run on the main thread

    private static final String CH_STATUS = "status", CH_ALERT = "alerts";
    private static final int ID_STATUS = 1, ID_FAILED = 2, ID_UPDATE = 3;
    private static final long TICK_MS = 15_000;

    private Handler h;
    private final Handler main = new Handler(Looper.getMainLooper());
    private HandlerThread thread;
    private ConnectivityManager cm;
    private NotificationManager nm;
    private volatile Network wifi;
    private long lastLive, retryAfter;
    private String lastError;
    private Boolean wasOnline;

    static void start(Context c, boolean force) {
        Intent i = new Intent(c, AutologinService.class).putExtra("force", force);
        try {
            if (Build.VERSION.SDK_INT >= 26) c.startForegroundService(i); else c.startService(i);
        } catch (Exception e) { Log.write(c, "Couldn't start the background service: " + e); }
    }

    static boolean isBad(String user) { Long t = badUntil.get(user); return t != null && System.currentTimeMillis() < t; }

    private final ConnectivityManager.NetworkCallback wifiCallback = new ConnectivityManager.NetworkCallback() {
        @Override public void onAvailable(Network n) { wifi = n; soon(1000); }
        @Override public void onLost(Network n) { if (n.equals(wifi)) { wifi = null; soon(0); } }
    };

    // Phone unlocked / screen on: check right away (timers pause while the phone sleeps).
    private final BroadcastReceiver screen = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) { soon(0); }
    };

    private final Runnable tick = new Runnable() {
        @Override public void run() {
            try { check(); } catch (Exception e) { Log.write(AutologinService.this, "Check error: " + e); }   // never let one bad check stop the loop
            h.removeCallbacks(this);
            if (wifi != null) h.postDelayed(this, TICK_MS);
        }
    };

    private void soon(long ms) { h.removeCallbacks(tick); h.postDelayed(tick, ms); }

    @Override public void onCreate() {
        super.onCreate();
        nm = getSystemService(NotificationManager.class);
        if (Build.VERSION.SDK_INT >= 26) {
            nm.createNotificationChannel(new NotificationChannel(CH_STATUS, "Login status", NotificationManager.IMPORTANCE_MIN));
            nm.createNotificationChannel(new NotificationChannel(CH_ALERT, "Login problems and updates", NotificationManager.IMPORTANCE_DEFAULT));
        }
        thread = new HandlerThread("checks");
        thread.start();
        h = new Handler(thread.getLooper());
        cm = getSystemService(ConnectivityManager.class);
        cm.registerNetworkCallback(new NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI).build(), wifiCallback);
        IntentFilter f = new IntentFilter(Intent.ACTION_USER_PRESENT);
        f.addAction(Intent.ACTION_SCREEN_ON);
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(screen, f, Context.RECEIVER_NOT_EXPORTED); else registerReceiver(screen, f);
        Log.write(this, "Started v" + Updater.version(this));
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (Build.VERSION.SDK_INT >= 29) startForeground(ID_STATUS, statusNotification(), Build.VERSION.SDK_INT >= 34 ? ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE : 0);
        else startForeground(ID_STATUS, statusNotification());
        if (intent != null && intent.getBooleanExtra("force", false)) h.post(() -> { retryAfter = 0; loggedIn = false; });
        soon(0);
        return START_STICKY;
    }

    @Override public void onDestroy() {
        try { cm.unregisterNetworkCallback(wifiCallback); unregisterReceiver(screen); } catch (Exception ignored) {}
        thread.quit();
        super.onDestroy();
    }

    @Override public IBinder onBind(Intent i) { return null; }

    private void check() {
        Network n = wifi;
        if (n == null) { loggedIn = false; set(IDLE, "Not connected to Wi-Fi. Waiting…"); return; }
        List<Store.Account> accounts = new ArrayList<>();
        for (Store.Account a : Store.load(this)) if (a.pass != null) accounts.add(a);
        if (accounts.isEmpty()) { set(IDLE, "Open the app and add your Wi-Fi login."); return; }

        boolean online = Portal.internetOk(this, n);
        if (wasOnline == null || online != wasOnline) { wasOnline = online; Log.write(this, online ? "Internet OK" : "Internet down"); }
        long now = System.currentTimeMillis();
        if (loggedIn && (!online || now - lastLive > 30_000)) {
            // Same keepalive the portal web page sends; it also catches a logout the internet check can miss.
            boolean alive = Portal.keepAlive(this, n, current);
            if (alive && online) { lastLive = now; set(OK, "Logged in as " + current + "."); return; }
            loggedIn = false;
            online = false;
            Log.write(this, "Session dropped, logging in again");
        }
        if (online) {
            set(OK, loggedIn ? "Logged in as " + current + "." : "Connected to the internet.");
            checkForUpdateDaily();
            return;
        }

        if (!Portal.reachable(this, n)) { set(IDLE, "Not on BITS Wi-Fi right now. Waiting…"); return; }
        if (now < retryAfter) return;   // don't hammer the portal with bad passwords

        List<Store.Account> toTry = new ArrayList<>();
        for (Store.Account a : accounts) if (!isBad(a.user)) toTry.add(a);
        if (toTry.isEmpty()) toTry = accounts;

        List<String> errors = new ArrayList<>();
        for (Store.Account a : toTry) {
            set(WORKING, "Logging in as " + a.user + "…");
            String err;
            try { err = Portal.login(this, n, a.user, a.pass); }
            catch (Exception e) { errors.add("Couldn't reach the login page (" + e.getMessage() + ")"); break; }
            if (err == null) {
                loggedIn = true; current = a.user; lastLive = now; lastError = null;
                Log.write(this, "Logged in as " + a.user);
                set(OK, "Logged in as " + a.user + ".");
                nm.cancel(ID_FAILED);
                try { cm.reportNetworkConnectivity(n, true); } catch (Exception ignored) {}   // makes Android re-check and drop "Sign in to network"
                return;
            }
            Log.write(this, a.user + ": " + err);
            errors.add(a.user + ": " + err);
            if (err.toLowerCase(java.util.Locale.ROOT).contains("invalid")) badUntil.put(a.user, now + 24 * 3600_000L);
        }
        retryAfter = now + 120_000;
        String msg = android.text.TextUtils.join("\n", errors);
        set(ERROR, "Login failed.\n" + msg + "\nWill retry in 2 minutes.");
        if (!msg.equals(lastError)) { lastError = msg; alert(ID_FAILED, "BITS Wi-Fi login failed", msg, openApp()); }
    }

    private void checkForUpdateDaily() {
        long now = System.currentTimeMillis();
        if (now < Store.prefs(this).getLong("nextUpdateCheck", 0)) return;
        Store.prefs(this).edit().putLong("nextUpdateCheck", now + 24 * 3600_000L).apply();
        new Thread(() -> {
            try {
                String v = Updater.newerVersion(this);
                if (v != null) alert(ID_UPDATE, "BITS Autologin v" + v + " is available", "Tap to download, then open the file to install. Your logins are kept.",
                        PendingIntent.getActivity(this, 1, new Intent(Intent.ACTION_VIEW, Uri.parse(Updater.APK_URL)), PendingIntent.FLAG_IMMUTABLE));
            } catch (Exception e) { Log.write(this, "Update check failed: " + e.getMessage()); }
        }).start();
    }

    private void set(int l, String text) {
        if (l == level && text.equals(status)) return;
        level = l;
        status = text;
        nm.notify(ID_STATUS, statusNotification());
        Runnable r = listener;
        if (r != null) main.post(r);
    }

    private PendingIntent openApp() {
        return PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class), PendingIntent.FLAG_IMMUTABLE);
    }

    private Notification.Builder builder(String channel) {
        Notification.Builder b = Build.VERSION.SDK_INT >= 26 ? new Notification.Builder(this, channel) : new Notification.Builder(this);
        return b.setSmallIcon(R.drawable.ic_stat).setColor(0xff1a165a);
    }

    private Notification statusNotification() {
        String title = level == OK ? "Online" : level == WORKING ? "Logging in…" : level == ERROR ? "Login failed" : "Waiting for BITS Wi-Fi";
        return builder(CH_STATUS).setContentTitle(title).setContentText(status.split("\n")[0])
                .setStyle(new Notification.BigTextStyle().bigText(status))
                .setOngoing(true).setShowWhen(false).setContentIntent(openApp()).build();
    }

    private void alert(int id, String title, String text, PendingIntent tap) {
        nm.notify(id, builder(CH_ALERT).setContentTitle(title).setContentText(text)
                .setStyle(new Notification.BigTextStyle().bigText(text)).setAutoCancel(true).setContentIntent(tap).build());
    }
}
