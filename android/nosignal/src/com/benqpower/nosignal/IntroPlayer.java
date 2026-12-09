package com.benqpower.nosignal;

import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.util.Log;

import java.io.BufferedReader;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Enumeration;
import java.util.List;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;

/**
 * Plays a frame zip (0000.jpg, 0001.jpg, ... + info.txt "fps=25", made by
 * tools\mp4-to-frames.cmd) into a ScreenView. Frames are decoded on this
 * thread; when decoding falls behind, frames are skipped to keep the timing.
 * Android's video player is deliberately not used: on this MStar display it
 * shares the video path with the HDMI input.
 */
public class IntroPlayer extends Thread {
    private static final String TAG = "BenQPowerNoSignal";

    public interface Listener {
        void onIntroFinished(Bitmap lastFrame);
    }

    private final String path;
    private final ScreenView view;
    private final long startDelayMs;
    private final Listener listener;
    private volatile boolean cancelled;

    public IntroPlayer(String path, ScreenView view, long startDelayMs, Listener listener) {
        super("IntroPlayer");
        this.path = path;
        this.view = view;
        this.startDelayMs = startDelayMs;
        this.listener = listener;
    }

    public void cancel() {
        cancelled = true;
        interrupt();
    }

    @Override
    public void run() {
        Bitmap last = null;
        ZipFile zip = null;
        try {
            zip = new ZipFile(path);
            List<ZipEntry> frames = frames(zip);
            double fps = readFps(zip);
            if (frames.isEmpty()) return;

            // Two bitmaps: decode into one while the other is on screen.
            Bitmap[] buf = new Bitmap[2];
            int cur = 0;
            last = decode(zip, frames.get(0), null);
            buf[0] = last;
            view.setBitmap(last);
            // Hold the first frame while the backlight comes on.
            if (startDelayMs > 0) Thread.sleep(startDelayMs);

            long start = System.currentTimeMillis();
            long frameMs = (long) (1000 / fps);
            int i = 1;
            while (i < frames.size() && !cancelled) {
                long due = start + i * frameMs;
                long now = System.currentTimeMillis();
                if (now > due + frameMs) {
                    // Behind: skip to the frame that is due now.
                    i = (int) Math.min(frames.size() - 1, (now - start) / frameMs);
                }
                int next = 1 - cur;
                Bitmap b = decode(zip, frames.get(i), buf[next]);
                if (b == null) { i++; continue; }
                buf[next] = b;
                long wait = start + i * frameMs - System.currentTimeMillis();
                if (wait > 0) Thread.sleep(wait);
                view.setBitmap(b);
                last = b;
                cur = next;
                i++;
            }
            if (!cancelled) Thread.sleep(frameMs);
        } catch (InterruptedException e) {
            // Cancelled.
        } catch (Throwable t) {
            Log.w(TAG, "intro failed", t);
        } finally {
            try { if (zip != null) zip.close(); } catch (Throwable ignored) { }
        }
        if (!cancelled && listener != null) listener.onIntroFinished(last);
    }

    private static List<ZipEntry> frames(ZipFile zip) {
        List<ZipEntry> list = new ArrayList<ZipEntry>();
        Enumeration<? extends ZipEntry> en = zip.entries();
        while (en.hasMoreElements()) {
            ZipEntry e = en.nextElement();
            if (!e.isDirectory() && e.getName().toLowerCase().endsWith(".jpg")) list.add(e);
        }
        Collections.sort(list, new java.util.Comparator<ZipEntry>() {
            @Override
            public int compare(ZipEntry a, ZipEntry b) {
                return a.getName().compareTo(b.getName());
            }
        });
        return list;
    }

    private static double readFps(ZipFile zip) {
        try {
            ZipEntry e = zip.getEntry("info.txt");
            if (e == null) return 25;
            BufferedReader r = new BufferedReader(new InputStreamReader(zip.getInputStream(e), "UTF-8"));
            String line;
            while ((line = r.readLine()) != null) {
                line = line.trim();
                if (line.startsWith("fps=")) {
                    double f = Double.parseDouble(line.substring(4));
                    r.close();
                    return f > 0 && f <= 60 ? f : 25;
                }
            }
            r.close();
        } catch (Throwable ignored) {
        }
        return 25;
    }

    /** Decodes a frame, reusing {@code reuse} when it has the right size. */
    static Bitmap decode(ZipFile zip, ZipEntry e, Bitmap reuse) {
        InputStream in = null;
        try {
            BitmapFactory.Options o = new BitmapFactory.Options();
            o.inPreferredConfig = Bitmap.Config.ARGB_8888;
            o.inMutable = true;
            if (reuse != null) o.inBitmap = reuse;
            in = zip.getInputStream(e);
            return BitmapFactory.decodeStream(in, null, o);
        } catch (IllegalArgumentException ex) {
            // inBitmap not usable (other size): decode into a new bitmap.
            if (reuse == null) return null;
            try { if (in != null) in.close(); } catch (Throwable ignored) { }
            return decode(zip, e, null);
        } catch (Throwable t) {
            return null;
        } finally {
            try { if (in != null) in.close(); } catch (Throwable ignored) { }
        }
    }

    /** The last frame of a frame zip (background for the no-signal screen), or null. */
    public static Bitmap lastFrame(String path) {
        ZipFile zip = null;
        try {
            zip = new ZipFile(path);
            List<ZipEntry> f = frames(zip);
            return f.isEmpty() ? null : decode(zip, f.get(f.size() - 1), null);
        } catch (Throwable t) {
            return null;
        } finally {
            try { if (zip != null) zip.close(); } catch (Throwable ignored) { }
        }
    }
}
