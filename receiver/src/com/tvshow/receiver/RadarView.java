package com.tvshow.receiver;

import android.animation.ValueAnimator;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.SweepGradient;
import android.util.AttributeSet;
import android.view.View;
import android.view.animation.LinearInterpolator;

/** Animated radar shown while the receiver negotiates a session. */
public final class RadarView extends View {
    private final Paint ring = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint sweep = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint core = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final float density;
    private ValueAnimator animator;
    private float angle;

    public RadarView(Context context) {
        this(context, null);
    }

    public RadarView(Context context, AttributeSet attrs) {
        super(context, attrs);
        density = getResources().getDisplayMetrics().density;
        ring.setStyle(Paint.Style.STROKE);
        ring.setStrokeWidth(1.5f * density);
        core.setColor(0xFF2BE0C4);
        core.setShadowLayer(16f * density, 0, 0, 0xAA2BE0C4);
        setLayerType(LAYER_TYPE_SOFTWARE, null);
    }

    @Override
    protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        animator = ValueAnimator.ofFloat(0f, 360f);
        animator.setDuration(2600L);
        animator.setRepeatCount(ValueAnimator.INFINITE);
        animator.setInterpolator(new LinearInterpolator());
        animator.addUpdateListener(a -> {
            angle = (float) a.getAnimatedValue();
            invalidate();
        });
        animator.start();
    }

    @Override
    protected void onDetachedFromWindow() {
        if (animator != null) animator.cancel();
        super.onDetachedFromWindow();
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        final float cx = getWidth() * 0.5f;
        final float cy = getHeight() * 0.5f;
        final float radius = Math.min(cx, cy) * 0.88f;

        for (int i = 1; i <= 3; i++) {
            ring.setColor(i == 2 ? 0x552BE0C4 : 0x2E9BB5D6);
            canvas.drawCircle(cx, cy, radius * i / 3f, ring);
        }

        sweep.setShader(new SweepGradient(cx, cy,
                new int[]{0x002BE0C4, 0x182BE0C4, 0xB82BE0C4},
                new float[]{0f, 0.55f, 1f}));
        canvas.save();
        canvas.rotate(angle, cx, cy);
        canvas.drawCircle(cx, cy, radius, sweep);
        canvas.restore();
        sweep.setShader(null);

        for (int i = 0; i < 4; i++) {
            double a = Math.toRadians(angle + i * 90 + 40);
            ring.setColor(0xCC2BE0C4);
            ring.setStyle(Paint.Style.FILL);
            canvas.drawCircle(cx + (float) Math.cos(a) * radius * 0.66f,
                    cy + (float) Math.sin(a) * radius * 0.66f, 3.2f * density, ring);
            ring.setStyle(Paint.Style.STROKE);
        }

        canvas.drawCircle(cx, cy, 8f * density, core);
        ring.setColor(0x66FFFFFF);
        ring.setStrokeWidth(2f * density);
        canvas.drawCircle(cx, cy, 17f * density, ring);
        ring.setStrokeWidth(1.5f * density);
    }
}
