package io.github.zrnik.aiusagewidget;

import android.annotation.SuppressLint;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.DashPathEffect;
import android.graphics.Paint;
import android.graphics.Path;
import android.text.TextPaint;
import android.text.TextUtils;
import android.util.TypedValue;
import android.view.View;

import java.util.List;
import java.util.function.DoubleFunction;

@SuppressLint("ViewConstructor") // Created by DetailsActivity with its data and axis labels.
final class UsageChart extends View {
    private static final int GREEN = 0xff81c784;
    private static final int ORANGE = 0xffffb74d;
    private static final int PURPLE = 0xffce93d8;
    private static final int RED = 0xffff8a80;
    private static final int BLUE = 0xff81d4fa;

    record Point(double position, double value) {}

    private final TextPaint text = new TextPaint(Paint.ANTI_ALIAS_FLAG);
    private final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Path area = new Path();
    private final DashPathEffect dashed;
    private final List<Point> points;
    private final double minimum;
    private final double maximum;
    private final double target;
    private final boolean percent;
    private final int lineColor;
    private final String[] scale;
    private final String startLabel;
    private final String endLabel;

    UsageChart(Context context, List<Point> points, double minimum, double maximum, double target,
               boolean percent, DoubleFunction<String> format, String startLabel, String endLabel) {
        super(context);
        this.points = points;
        this.minimum = minimum;
        this.maximum = maximum;
        this.target = target;
        this.percent = percent;
        this.startLabel = startLabel;
        this.endLabel = endLabel;
        lineColor = target > 0 && points.get(points.size() - 1).value() >= target ? BLUE : GREEN;
        scale = new String[] { format.apply(minimum), format.apply(minimum / 2 + maximum / 2), format.apply(maximum) };
        dashed = new DashPathEffect(new float[] { dp(4), dp(3) }, 0);

        TypedValue textColor = new TypedValue();
        context.getTheme().resolveAttribute(android.R.attr.textColorSecondary, textColor, true);
        text.setColor(textColor.resourceId == 0 ? textColor.data : context.getColor(textColor.resourceId));
        text.setTextSize(TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_SP, 11,
                getResources().getDisplayMetrics()));
        setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_YES);
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        float labelWidth = 0;
        for (String label : scale) {
            labelWidth = Math.max(labelWidth, text.measureText(label));
        }
        labelWidth = Math.min(labelWidth, getWidth() / 3f);
        float left = labelWidth + dp(8);
        float right = getWidth() - dp(3);
        float top = text.getTextSize();
        float bottom = getHeight() - text.getTextSize() - dp(10);
        if (right <= left || bottom <= top) {
            return;
        }

        stroke.setStrokeWidth(dp(1));
        stroke.setColor(0x507e8891);
        for (int i = 0; i < scale.length; i++) {
            float y = bottom - (bottom - top) * i / (scale.length - 1);
            canvas.drawLine(left, y, right, y, stroke);
            CharSequence label = TextUtils.ellipsize(scale[i], text, labelWidth, TextUtils.TruncateAt.END);
            canvas.drawText(label, 0, label.length(), 0, y - (text.ascent() + text.descent()) / 2, text);
        }
        canvas.drawText(startLabel, left, getHeight() - dp(3), text);
        if (text.measureText(startLabel) + text.measureText(endLabel) + dp(12) <= right - left) {
            canvas.drawText(endLabel, right - text.measureText(endLabel), getHeight() - dp(3), text);
        }

        if (target > 0) {
            float goalY = y(target, top, bottom);
            stroke.setPathEffect(dashed);
            stroke.setColor(0xffaeb9c4);
            canvas.drawLine(left, goalY, right, goalY, stroke);
            stroke.setColor(0x87aeb9c4);
            canvas.drawLine(left, y(0, top, bottom), right, goalY, stroke);
            stroke.setPathEffect(null);
        }

        Point first = points.get(0);
        float firstX = x(first, left, right);
        float firstY = y(first.value(), top, bottom);
        if (points.size() == 1) {
            stroke.setColor(percent ? usageColor(first.value()) : lineColor);
            canvas.drawCircle(firstX, firstY, dp(3), stroke);
            return;
        }

        area.rewind();
        area.moveTo(firstX, firstY);
        for (Point point : points) {
            area.lineTo(x(point, left, right), y(point.value(), top, bottom));
        }
        area.lineTo(x(points.get(points.size() - 1), left, right), y(0, top, bottom));
        area.lineTo(firstX, y(0, top, bottom));
        area.close();
        stroke.setColor((lineColor & 0x00ffffff) | 0x28000000);
        canvas.drawPath(area, stroke);

        stroke.setStrokeWidth(dp(2));
        float lastX = firstX;
        float lastY = firstY;
        double lastValue = first.value();
        for (int i = 1; i < points.size(); i++) {
            Point point = points.get(i);
            float nextX = x(point, left, right);
            float nextY = y(point.value(), top, bottom);
            stroke.setColor(percent ? usageColor(lastValue) : lineColor);
            canvas.drawLine(lastX, lastY, nextX, nextY, stroke);
            lastX = nextX;
            lastY = nextY;
            lastValue = point.value();
        }
        stroke.setColor(percent ? usageColor(lastValue) : lineColor);
        canvas.drawCircle(lastX, lastY, dp(2.5f), stroke);
    }

    private static float x(Point point, float left, float right) {
        return left + (float) Math.max(0, Math.min(1, point.position())) * (right - left);
    }

    private float y(double value, float top, float bottom) {
        double fraction = (value / 2 - minimum / 2) / (maximum / 2 - minimum / 2);
        return bottom - (float) Math.max(0, Math.min(1, fraction)) * (bottom - top);
    }

    private static int usageColor(double value) {
        if (value >= 100) {
            return RED;
        }
        if (value >= 90) {
            return PURPLE;
        }
        return value >= 75 ? ORANGE : GREEN;
    }

    private float dp(float value) {
        return value * getResources().getDisplayMetrics().density;
    }
}
