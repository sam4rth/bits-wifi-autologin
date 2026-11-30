package io.github.sam4rth.bitsautologin;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/** Starts the background service after the phone restarts or the app is updated. */
public final class BootReceiver extends BroadcastReceiver {
    @Override public void onReceive(Context c, Intent i) {
        String a = i.getAction();
        if (!Intent.ACTION_BOOT_COMPLETED.equals(a) && !Intent.ACTION_MY_PACKAGE_REPLACED.equals(a)) return;
        if (!Store.load(c).isEmpty()) AutologinService.start(c, false);
    }
}
