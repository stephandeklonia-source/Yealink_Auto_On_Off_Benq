package com.benqpower.nosignal;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Rect;
import android.graphics.Typeface;
import android.view.View;

/**
 * Full-screen view: a bitmap scaled to the screen (intro frame or background)
 * and, in no-signal mode, white text in the top right corner.
 */
public class ScreenView extends View {
    private final Paint bitmapPaint = new Paint(Paint.FILTER_BITMAP_FLAG | Paint.DITHER_FLAG);
    private final Paint textPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Rect dst = new Rect();
    private Bitmap bitmap;
    private String text;
    private float shiftX;
    private float shiftY;

    public ScreenView(Context context) {
        super(context);
        textPaint.setColor(Color.WHITE);
        textPaint.setTypeface(Typeface.create(Typeface.SANS_SERIF, Typeface.NORMAL));
        textPaint.setTextAlign(Paint.Align.RIGHT);
        textPaint.setShadowLayer(4f, 0f, 2f, Color.argb(160, 0, 0, 0));
        setBackgroundColor(Color.BLACK);
    }

    /** Called from any thread; the view redraws on the UI thread. */
    public void setBitmap(Bitmap b) {
        synchronized (this) {
            bitmap = b;
        }
        postInvalidate();
    }

    public void setText(String t) {
        text = t;
        invalidate();
    }

    /** Small offset of the text against burn-in. */
    public void setShift(float x, float y) {
        shiftX = x;
        shiftY = y;
        invalidate();
    }

    @Override
    protected void onDraw(Canvas c) {
        int w = getWidth();
        int h = getHeight();
        synchronized (this) {
            if (bitmap != null && !bitmap.isRecycled()) {
                dst.set(0, 0, w, h);
                c.drawBitmap(bitmap, null, dst, bitmapPaint);
            }
        }
        if (text != null && text.length() > 0) {
            float size = w / 42f;
            textPaint.setTextSize(size);
            float margin = w / 30f;
            c.drawText(text, w - margin + shiftX, margin + size + shiftY, textPaint);
        }
    }
}
