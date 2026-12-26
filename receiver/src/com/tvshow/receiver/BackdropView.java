package com.tvshow.receiver;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.RadialGradient;
import android.graphics.Shader;
import android.util.AttributeSet;
import android.view.View;

/** Lightweight ambient background used by the idle and connecting screens. */
public final class BackdropView extends View {
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint grid = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final float density;

    public BackdropView(Context context) {
        this(context, null);
    }

    public BackdropView(Context context, AttributeSet attrs) {
        super(context, attrs);
        density = getResources().getDisplayMetrics().density;
        grid.setColor(0x0BFFFFFF);
        grid.setStrokeWidth(Math.max(1f, density * 0.7f));
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        final int w = getWidth();
        final int h = getHeight();
        if (w <= 0 || h <= 0) return;

        paint.setShader(new LinearGradient(0, 0, w, h,
                new int[]{0xFF0C1729, 0xFF070C17, 0xFF04070E}, null, Shader.TileMode.CLAMP));
        canvas.drawRect(0, 0, w, h, paint);

        paint.setShader(new RadialGradient(w * 0.84f, h * 0.08f, Math.max(w, h) * 0.62f,
                new int[]{0x5024DCC6, 0x1A1E9FB5, 0x001E9FB5}, new float[]{0f, 0.48f, 1f},
                Shader.TileMode.CLAMP));
        canvas.drawRect(0, 0, w, h, paint);

        paint.setShader(new RadialGradient(w * 0.05f, h * 0.96f, Math.max(w, h) * 0.55f,
                new int[]{0x4A3B6FE8, 0x142C54C8, 0x002C54C8}, new float[]{0f, 0.5f, 1f},
                Shader.TileMode.CLAMP));
        canvas.drawRect(0, 0, w, h, paint);
        paint.setShader(null);

        final float step = 86f * density;
        for (float x = w * 0.5f; x < w; x += step) canvas.drawLine(x, 0, x, h, grid);
        for (float y = 0; y < h; y += step) canvas.drawLine(0, y, w, y, grid);
    }
}
