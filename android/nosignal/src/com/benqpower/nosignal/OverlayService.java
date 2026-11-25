package com.benqpower.nosignal;

import android.app.ActivityManager;
import android.app.Service;
import android.app.usage.UsageEvents;
import android.app.usage.UsageStatsManager;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.PixelFormat;
import android.os.Handler;
import android.os.IBinder;
import android.util.Log;
import android.view.Gravity;
import android.view.WindowManager;

import java.io.File;
import java.lang.reflect.Method;
import java.util.List;
import java.util.Random;

/**
 * Full-screen overlay for the BenQ RM5501K, driven by BenQPower over ADB.
 *
 * Intro: BenQPower starts the service with "--ez intro true" just before it
 * switches the display on over LAN. The service plays the frame zip (made
 * from an MP4) once, over everything.
 *
 * No signal: while BenQ's TV app is in front and the MStar TV API reports no
 * stable signal on the current input, the overlay shows a dark background (the
 * last intro frame, or the configured image) with white text in the top right
 * corner. After the intro it switches straight to this when there is still no
 * HDMI signal.
 *
 * The overlay never takes touches. Settings come as extras on the start intent
 * and are kept in SharedPreferences:
 *   text        - no-signal text (default "No signal")
 *   image       - background JPEG, used when there is no intro
 *   intro_file  - frame zip for the intro
 *   intro_delay - ms to hold the first intro frame (backlight coming on)
 */
public class OverlayService extends Service {
    private static final String TAG = "BenQPowerNoSignal";
    private static final String TV_PACKAGE = "com.mstar.tv.tvplayer.ui";
    // The MStar API sees signal loss ~3 s before BenQ shows its own text, so 500 ms is
    // plenty (each call also logs in logcat). The "TV app in front" check is cached.
    private static final long POLL_MS = 500;
    private static final long FRONT_CHECK_MS = 1000;
    // After the intro, wait this long for HDMI before showing "No signal" text;
    // the overlay stays up meanwhile, so BenQ's screen never shows through.
    private static final long AFTER_INTRO_GRACE_MS = 3000;
    private static final long SHIFT_MS = 3 * 60 * 1000;
    private static final int SHIFT_PX = 8;

    private final Handler handler = new Handler();
    private final Random random = new Random();
    private WindowManager windowManager;
    private ScreenView view;
    private IntroPlayer intro;
    private Bitmap background;
    private boolean backgroundLoaded;
    private String text = "No signal";
    private String image = "";
    private String introFile = "";
    private long introDelay = 1000;
    private int noSignalCount;
    private int signalCount;
    private long nextShift;
    private long previewUntil;
    private long eventsFrom;
    private String foregroundFromEvents;
    private boolean tvInFront;
    private long nextFrontCheck;
    private long graceUntil;
    private String frontPackage = "";
    private String lastLogged = "";

    private final Runnable poll = new Runnable() {
        @Override
        public void run() {
            try {
                check();
            } catch (Throwable t) {
                Log.w(TAG, "check failed", t);
            }
            handler.postDelayed(this, POLL_MS);
        }
    };

    @Override
    public void onCreate() {
        super.onCreate();
        windowManager = (WindowManager) getSystemService(Context.WINDOW_SERVICE);
        SharedPreferences p = getSharedPreferences("settings", MODE_PRIVATE);
        text = p.getString("text", text);
        image = p.getString("image", image);
        introFile = p.getString("intro_file", introFile);
        introDelay = p.getLong("intro_delay", introDelay);
        eventsFrom = System.currentTimeMillis() - 6L * 3600 * 1000;
        handler.post(poll);
        Log.i(TAG, "started");
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent == null) return START_STICKY;
        SharedPreferences.Editor e = getSharedPreferences("settings", MODE_PRIVATE).edit();
        boolean changed = false;
        String t = intent.getStringExtra("text");
        if (t != null && t.length() > 0 && !t.equals(text)) { text = t; e.putString("text", t); changed = true; }
        String i = intent.getStringExtra("image");
        if (i != null && !i.equals(image)) { image = i; e.putString("image", i); changed = true; }
        String f = intent.getStringExtra("intro_file");
        if (f != null && !f.equals(introFile)) { introFile = f; e.putString("intro_file", f); changed = true; }
        if (intent.hasExtra("intro_delay")) {
            introDelay = Math.max(0, intent.getIntExtra("intro_delay", 1000));
            e.putLong("intro_delay", introDelay);
        }
        e.apply();
        if (changed) {
            // New files or text: reload the background on the next show.
            backgroundLoaded = false;
            background = null;
            if (view != null && intro == null) showNoSignal();
        }

        if (intent.getBooleanExtra("intro", false)) startIntro();
        // Test: "--ez preview true" shows the no-signal screen for 20 seconds.
        if (intent.getBooleanExtra("preview", false)) {
            previewUntil = System.currentTimeMillis() + 20000;
            if (intro == null) showNoSignal();
        }
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        handler.removeCallbacks(poll);
        if (intro != null) intro.cancel();
        removeView();
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    // ------------------------------------------------------------------ intro

    private void startIntro() {
        if (introFile == null || introFile.length() == 0 || !new File(introFile).canRead()) {
            Log.w(TAG, "no intro file: " + introFile);
            return;
        }
        if (intro != null) intro.cancel();
        graceUntil = 0;
        addView();
        view.setText(null);
        view.setShift(0, 0);
        Log.i(TAG, "intro started");
        intro = new IntroPlayer(introFile, view, introDelay, new IntroPlayer.Listener() {
            @Override
            public void onIntroFinished(final Bitmap lastFrame) {
                handler.post(new Runnable() {
                    @Override
                    public void run() {
                        intro = null;
                        if (lastFrame != null && background == null) {
                            background = lastFrame;
                            backgroundLoaded = true;
                        }
                        boolean signal = signalPresent();
                        Log.i(TAG, "intro finished, signal=" + signal + " tvInFront=" + isTvInFront());
                        if (signal || !isTvInFront()) {
                            // HDMI picture is there (or another app is in front): done.
                            removeView();
                        } else {
                            // Keep covering the screen: show the dark last frame and give
                            // HDMI a moment before the text appears. BenQ's screen never shows.
                            showNoSignal();
                            view.setText(null);
                            graceUntil = System.currentTimeMillis() + AFTER_INTRO_GRACE_MS;
                        }
                    }
                });
            }
        });
        intro.start();
    }

    // ------------------------------------------------------------------ no signal

    /** Logs every change of signal / front app, to diagnose on the display. */
    private void logState(boolean signal, boolean front) {
        String s = "signal=" + signal + " (" + signalSource + ") tvInFront=" + front + " front=" + frontPackage + " overlay=" + (view != null);
        if (!s.equals(lastLogged)) { lastLogged = s; Log.i(TAG, "state " + s); }
    }

    // MStar TV API (com.mstar.android.jar is on the boot class path). The TV app
    // itself uses TvCommonManager.isSignalStable(currentInputSource); it reacts
    // before BenQ's own no-signal text. ktc.status.signal is only a fallback: BenQ
    // sets it to "0" on no signal but often does not set it back to "1".
    private Object tvManager;
    private Method getSource;
    private Method isStable;
    private boolean tvApiFailed;
    private String signalSource = "";

    private boolean signalPresent() {
        if (!tvApiFailed) {
            try {
                if (tvManager == null) {
                    Class<?> c = Class.forName("com.mstar.android.tv.TvCommonManager");
                    tvManager = c.getMethod("getInstance").invoke(null);
                    getSource = c.getMethod("getCurrentTvInputSource");
                    isStable = c.getMethod("isSignalStable", int.class);
                }
                int src = (Integer) getSource.invoke(tvManager);
                signalSource = "src " + src;
                return (Boolean) isStable.invoke(tvManager, src);
            } catch (Throwable t) {
                tvApiFailed = true;
                Log.w(TAG, "MStar TV API not usable, falling back to ktc.status.signal", t);
            }
        }
        signalSource = "prop";
        return !"0".equals(getProperty("ktc.status.signal"));
    }

    private void check() {
        if (intro != null) return; // The intro always plays to the end.
        long now = System.currentTimeMillis();
        if (graceUntil > 0) {
            // Just after the intro: hide as soon as HDMI is there, else show the text.
            if (signalPresent()) {
                graceUntil = 0;
                removeView();
                Log.i(TAG, "signal after intro");
            } else if (now >= graceUntil) {
                graceUntil = 0;
                if (view != null) view.setText(text);
                Log.i(TAG, "no signal after intro");
            }
            return;
        }
        boolean signal = signalPresent();
        boolean front = isTvInFront();
        logState(signal, front);
        boolean noSignal = now < previewUntil || (!signal && front);
        if (noSignal) { noSignalCount++; signalCount = 0; } else { signalCount++; noSignalCount = 0; }
        // Show at once (BenQ's text must not stay visible); hide only when the
        // signal is there for two polls in a row (avoids flicker while switching).
        if (view == null && noSignalCount >= 1) { showNoSignal(); Log.i(TAG, "no signal -> show"); }
        else if (view != null && signalCount >= 2) { removeView(); Log.i(TAG, "signal -> hide"); }

        if (view != null && System.currentTimeMillis() >= nextShift) {
            view.setShift(random.nextInt(2 * SHIFT_PX + 1) - SHIFT_PX, random.nextInt(2 * SHIFT_PX + 1) - SHIFT_PX);
            nextShift = System.currentTimeMillis() + SHIFT_MS;
        }
    }

    private void showNoSignal() {
        addView();
        view.setBitmap(loadBackground());
        view.setText(text);
        nextShift = System.currentTimeMillis() + SHIFT_MS;
    }

    /** Background: last frame of the intro, else the configured image, else black. */
    private Bitmap loadBackground() {
        if (backgroundLoaded) return background;
        backgroundLoaded = true;
        if (introFile != null && introFile.length() > 0 && new File(introFile).canRead())
            background = IntroPlayer.lastFrame(introFile);
        if (background == null && image != null && image.length() > 0 && new File(image).canRead())
            background = BitmapFactory.decodeFile(image);
        return background;
    }

    // ------------------------------------------------------------------ window

    private void addView() {
        if (view != null) return;
        view = new ScreenView(this);
        WindowManager.LayoutParams lp = new WindowManager.LayoutParams(
                WindowManager.LayoutParams.MATCH_PARENT,
                WindowManager.LayoutParams.MATCH_PARENT,
                WindowManager.LayoutParams.TYPE_SYSTEM_ALERT,
                WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                        | WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE
                        | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN
                        | WindowManager.LayoutParams.FLAG_FULLSCREEN,
                PixelFormat.OPAQUE);
        lp.gravity = Gravity.TOP | Gravity.LEFT;
        try {
            windowManager.addView(view, lp);
            Log.i(TAG, "overlay shown");
        } catch (Throwable t) {
            Log.w(TAG, "cannot show overlay", t);
            view = null;
        }
    }

    private void removeView() {
        if (view == null) return;
        try {
            windowManager.removeView(view);
        } catch (Throwable t) {
            Log.w(TAG, "cannot remove overlay", t);
        }
        view = null;
        Log.i(TAG, "overlay hidden");
    }

    // ------------------------------------------------------------------ helpers

    private static String getProperty(String key) {
        try {
            Class<?> c = Class.forName("android.os.SystemProperties");
            Method m = c.getMethod("get", String.class);
            return (String) m.invoke(null, key);
        } catch (Throwable t) {
            return null;
        }
    }

    /**
     * True when BenQ's TV app is the visible app. Android 5.0 still lists all
     * processes; when that list is restricted, usage events are used (needs
     * "appops set com.benqpower.nosignal GET_USAGE_STATS allow").
     */
    private boolean isTvInFront() {
        long now = System.currentTimeMillis();
        if (now < nextFrontCheck) return tvInFront;
        tvInFront = checkTvInFront();
        nextFrontCheck = now + FRONT_CHECK_MS;
        return tvInFront;
    }

    private boolean checkTvInFront() {
        ActivityManager am = (ActivityManager) getSystemService(Context.ACTIVITY_SERVICE);
        List<ActivityManager.RunningAppProcessInfo> procs = am.getRunningAppProcesses();
        if (procs != null && procs.size() > 1) {
            StringBuilder fg = new StringBuilder();
            boolean tv = false;
            for (ActivityManager.RunningAppProcessInfo p : procs) {
                if (p.importance != ActivityManager.RunningAppProcessInfo.IMPORTANCE_FOREGROUND) continue;
                if (p.processName != null && p.processName.equals(getPackageName())) continue;
                if (fg.length() > 0) fg.append(',');
                fg.append(p.processName);
                if (p.processName != null && p.processName.startsWith(TV_PACKAGE)) tv = true;
                if (p.pkgList != null) {
                    for (String pkg : p.pkgList) if (TV_PACKAGE.equals(pkg)) tv = true;
                }
            }
            frontPackage = fg.toString();
            return tv;
        }
        frontPackage = String.valueOf(foregroundFromEvents());
        return TV_PACKAGE.equals(frontPackage);
    }

    private String foregroundFromEvents() {
        try {
            UsageStatsManager usm = (UsageStatsManager) getSystemService("usagestats");
            long now = System.currentTimeMillis();
            UsageEvents events = usm.queryEvents(eventsFrom, now);
            UsageEvents.Event e = new UsageEvents.Event();
            while (events.hasNextEvent()) {
                events.getNextEvent(e);
                if (e.getEventType() == UsageEvents.Event.MOVE_TO_FOREGROUND) foregroundFromEvents = e.getPackageName();
            }
            eventsFrom = now;
        } catch (Throwable t) {
            // No usage access: keep the last known value.
        }
        return foregroundFromEvents;
    }
}
