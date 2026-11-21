package com.benqpower.nosignal;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/** Starts the overlay service after the display has booted. */
public class BootReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        context.startService(new Intent(context, OverlayService.class));
    }
}
