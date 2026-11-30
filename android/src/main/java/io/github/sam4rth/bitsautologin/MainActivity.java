package io.github.sam4rth.bitsautologin;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageManager;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.PowerManager;
import android.provider.Settings;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.view.inputmethod.InputMethodManager;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.util.List;

public final class MainActivity extends Activity {
    private TextView statusV, hint, versionV;
    private LinearLayout list;
    private EditText user, pass;
    private Button battery, update;

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        setContentView(R.layout.main);
        statusV = findViewById(R.id.status);
        hint = findViewById(R.id.list_hint);
        versionV = findViewById(R.id.version);
        list = findViewById(R.id.list);
        user = findViewById(R.id.user);
        pass = findViewById(R.id.pass);
        battery = findViewById(R.id.battery);
        update = findViewById(R.id.update);

        // Android 15+ draws behind the status bar and keyboard; pad for them.
        View root = findViewById(R.id.root), content = findViewById(R.id.content);
        root.setOnApplyWindowInsetsListener((v, in) -> {
            int bottom = Build.VERSION.SDK_INT >= 30
                    ? in.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.ime()).bottom : in.getSystemWindowInsetBottom();
            v.setPadding(0, in.getSystemWindowInsetTop(), 0, 0);
            content.setPadding(content.getPaddingLeft(), content.getPaddingTop(), content.getPaddingRight(), dp(16) + bottom);
            return in;
        });

        applyTestOverrides(getIntent());
        CheckBox show = findViewById(R.id.show);
        show.setOnCheckedChangeListener((b, on) -> {
            pass.setInputType(InputType.TYPE_CLASS_TEXT | (on ? InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD : InputType.TYPE_TEXT_VARIATION_PASSWORD));
            pass.setSelection(pass.getText().length());
        });
        findViewById(R.id.add).setOnClickListener(v -> add());
        battery.setOnClickListener(v -> askBattery());
        update.setOnClickListener(v -> startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(Updater.APK_URL))));
        findViewById(R.id.share_log).setOnClickListener(v -> shareLog());
        versionV.setText("Version " + Updater.version(this));

        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, 1);
        AutologinService.start(this, false);
    }

    @Override protected void onNewIntent(Intent i) { super.onNewIntent(i); applyTestOverrides(i); }

    /** Debug builds only: point the app at the fake test portal (adb shell am start ... --es portal URL --es probe URL). */
    private void applyTestOverrides(Intent i) {
        if ((getApplicationInfo().flags & ApplicationInfo.FLAG_DEBUGGABLE) == 0 || i == null) return;
        for (String k : new String[]{"portal", "probe"})
            if (i.hasExtra(k)) {
                String v = i.getStringExtra(k);
                if (v == null || v.isEmpty()) Store.prefs(this).edit().remove(k).apply(); else Store.prefs(this).edit().putString(k, v).apply();
            }
    }

    @Override protected void onResume() {
        super.onResume();
        AutologinService.listener = this::refresh;
        refresh();
        PowerManager pm = getSystemService(PowerManager.class);
        battery.setVisibility(pm.isIgnoringBatteryOptimizations(getPackageName()) ? View.GONE : View.VISIBLE);
        new Thread(() -> {
            try {
                String v = Updater.newerVersion(this);
                if (v != null) runOnUiThread(() -> { update.setText("Download update (v" + v + ")"); update.setVisibility(View.VISIBLE); });
            } catch (Exception ignored) {}   // offline or behind the portal: try again next time
        }).start();
    }

    @Override protected void onPause() { AutologinService.listener = null; super.onPause(); }

    private void refresh() {
        int l = AutologinService.level;
        statusV.setText(AutologinService.status);
        statusV.setTextColor(l == AutologinService.OK ? 0xff1f7a46 : l == AutologinService.ERROR ? 0xffb3141b : 0xff1b1a33);
        GradientDrawable bg = new GradientDrawable();
        bg.setCornerRadius(dp(12));
        bg.setColor(l == AutologinService.OK ? 0xffe7f4ec : l == AutologinService.ERROR ? 0xfffdecec : l == AutologinService.WORKING ? 0xfffdf4e1 : 0xffe8f5fb);
        statusV.setBackground(bg);

        list.removeAllViews();
        List<Store.Account> all = Store.load(this);
        for (int i = 0; i < all.size(); i++) list.addView(row(i, all.get(i)));
        hint.setText(all.isEmpty() ? "No logins yet. Add one below." : "Tried top to bottom. If one fails, the next one is used.");
    }

    private View row(int i, Store.Account a) {
        LinearLayout r = new LinearLayout(this);
        r.setGravity(Gravity.CENTER_VERTICAL);
        r.setPadding(0, dp(4), 0, dp(4));
        TextView name = new TextView(this);
        name.setText((i + 1) + ".  " + a.user);
        name.setTextSize(16);
        name.setTextColor(0xff1b1a33);
        r.addView(name, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        String badge = null;
        int color = 0xffb3141b;
        if (a.pass == null) badge = "ADD AGAIN";
        else if (AutologinService.loggedIn && a.user.equals(AutologinService.current)) { badge = "✓ IN USE"; color = 0xff1f7a46; }
        else if (AutologinService.isBad(a.user)) badge = "✗ WRONG PASSWORD";
        if (badge != null) {
            TextView b = new TextView(this);
            b.setText(badge);
            b.setTextSize(12);
            b.setTextColor(color);
            r.addView(b);
        }
        if (i > 0) r.addView(small("↑", "Move up", v -> move(i)));
        r.addView(small("✕", "Remove " + a.user, v -> confirmRemove(i, a.user)));
        return r;
    }

    private Button small(String text, String description, View.OnClickListener click) {
        Button b = new Button(this, null, android.R.attr.borderlessButtonStyle);
        b.setText(text);
        b.setTextSize(18);
        b.setContentDescription(description);
        b.setMinWidth(dp(44));
        b.setMinimumWidth(dp(44));
        b.setOnClickListener(click);
        return b;
    }

    private void add() {
        String u = user.getText().toString().trim(), p = pass.getText().toString();
        if (u.isEmpty() || p.isEmpty()) { statusV.setText("Please enter both username and password."); return; }
        List<Store.Account> all = Store.load(this);
        Store.Account fresh = new Store.Account(u, p, null);
        int existing = -1;
        for (int i = 0; i < all.size(); i++) if (all.get(i).user.equalsIgnoreCase(u)) existing = i;
        if (existing >= 0) all.set(existing, fresh); else all.add(fresh);   // same username again = update its password
        Store.save(this, all);
        AutologinService.badUntil.remove(u);
        user.setText("");
        pass.setText("");
        user.clearFocus();
        getSystemService(InputMethodManager.class).hideSoftInputFromWindow(pass.getWindowToken(), 0);
        refresh();
        statusV.setText("Saved. Logging in…");
        AutologinService.start(this, true);
    }

    private void move(int i) {
        List<Store.Account> all = Store.load(this);
        all.add(i - 1, all.remove(i));
        Store.save(this, all);
        refresh();
    }

    private void confirmRemove(int i, String name) {
        new AlertDialog.Builder(this).setMessage("Remove " + name + "?")
                .setPositiveButton("Remove", (d, w) -> {
                    List<Store.Account> all = Store.load(this);
                    if (i < all.size()) { all.remove(i); Store.save(this, all); }
                    refresh();
                })
                .setNegativeButton("Cancel", null).show();
    }

    private void askBattery() {
        try {
            startActivity(new Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:" + getPackageName())));
        } catch (Exception e) {
            startActivity(new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS));
        }
    }

    private void shareLog() {
        String log = Log.read(this);
        if (log.length() > 50_000) log = log.substring(log.length() - 50_000);
        Intent s = new Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, "BITS Autologin v" + Updater.version(this) + " log\n\n" + log);
        startActivity(Intent.createChooser(s, "Share log"));
    }

    private int dp(int v) { return Math.round(v * getResources().getDisplayMetrics().density); }
}
