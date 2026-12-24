package com.deskpip.phone;

import android.app.Activity;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.hardware.Camera;
import android.os.Bundle;
import android.util.Log;
import android.view.Gravity;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.WindowManager;
import android.widget.FrameLayout;
import android.widget.TextView;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.util.List;

/** The camera. Pictures go to the laptop and are then removed from this phone; they never enter its gallery. */
public final class Lens extends Activity implements SurfaceHolder.Callback {
    private static final int INK = 0xFF1B1A21, CREAM = 0xFFF7ECD3, AMBER = 0xFFFFB52E;
    private Camera cam;
    private SurfaceView view;
    private TextView kind, light, word;
    private boolean page = true, lit, busy;

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        FrameLayout f = new FrameLayout(this);
        f.setBackgroundColor(INK);
        view = new SurfaceView(this);
        view.getHolder().addCallback(this);
        f.addView(view, new FrameLayout.LayoutParams(-1, -1, Gravity.CENTER));
        view.setOnClickListener(new View.OnClickListener() { @Override public void onClick(View v) { focus(null); } });
        button(f, "Back", Gravity.TOP | Gravity.LEFT, 0, new Runnable() { @Override public void run() { finish(); } });
        kind = button(f, "Page", Gravity.TOP | Gravity.RIGHT, 0, new Runnable() { @Override public void run() { page = !page; tune(); } });
        light = button(f, "Light", Gravity.TOP | Gravity.RIGHT, 118, new Runnable() { @Override public void run() { lit = !lit; tune(); } });
        word = button(f, "Fill the screen with the page", Gravity.BOTTOM | Gravity.LEFT, 0, null);
        TextView shoot = new TextView(this);
        GradientDrawable ring = new GradientDrawable();
        ring.setShape(GradientDrawable.OVAL); ring.setColor(CREAM); ring.setStroke(px(6), AMBER);
        shoot.setBackground(ring);
        shoot.setContentDescription("Take the picture");
        shoot.setOnClickListener(new View.OnClickListener() { @Override public void onClick(View v) { shoot(); } });
        FrameLayout.LayoutParams p = new FrameLayout.LayoutParams(px(76), px(76), Gravity.RIGHT | Gravity.CENTER_VERTICAL);
        p.rightMargin = px(16);
        f.addView(shoot, p);
        setContentView(f);
    }

    private int px(int dp) { return Math.round(dp * getResources().getDisplayMetrics().density); }

    private TextView button(FrameLayout f, String s, int where, int shift, final Runnable r) {
        TextView t = new TextView(this);
        t.setText(s); t.setTextSize(19); t.setTextColor(CREAM); t.setBackgroundColor(INK); t.setGravity(Gravity.CENTER);
        t.setTypeface(Typeface.create("sans-serif-condensed", Typeface.BOLD));
        t.setPadding(px(18), 0, px(18), 0); t.setMinWidth(px(96));
        if (r != null) t.setOnClickListener(new View.OnClickListener() { @Override public void onClick(View v) { r.run(); } });
        FrameLayout.LayoutParams p = new FrameLayout.LayoutParams(-2, px(50), where);
        p.setMargins(px(12), px(10), px(12 + shift), px(10));
        f.addView(t, p);
        return t;
    }

    @Override public void surfaceCreated(SurfaceHolder h) {
        try { cam = Camera.open(); cam.setPreviewDisplay(h); }
        catch (Exception e) { word.setText("The camera is busy. Close other camera apps and try again."); close(); }
    }
    @Override public void surfaceChanged(SurfaceHolder h, int f, int w, int ht) {
        if (cam == null) return;
        tune();
        cam.startPreview();
        Camera.Size s = cam.getParameters().getPreviewSize();           // show all of the picture, unstretched
        int tall = ((View) view.getParent()).getHeight(), wide = Math.min(((View) view.getParent()).getWidth(), tall * s.width / s.height);
        FrameLayout.LayoutParams p = (FrameLayout.LayoutParams) view.getLayoutParams();
        if (p.width != wide) { p.width = wide; p.height = tall; view.setLayoutParams(p); }
    }
    @Override public void surfaceDestroyed(SurfaceHolder h) { close(); }
    private void close() { if (cam != null) { cam.release(); cam = null; } }

    private static Camera.Size biggest(List<Camera.Size> all, float shape, int limit) {
        Camera.Size best = null;
        for (Camera.Size s : all) {
            if (s.width > limit || shape > 0 && Math.abs((float) s.width / s.height - shape) > 0.03f) continue;
            if (best == null || s.width * s.height > best.width * best.height) best = s;
        }
        return best != null ? best : all.get(0);
    }

    /** The best this sensor gives: full size, least compression, no 50 Hz lamp stripes, a little brighter for paper, HDR for scenes. */
    private void tune() {
        kind.setText(page ? "Page" : "Photo");
        light.setTextColor(lit ? AMBER : CREAM);
        word.setText(page ? "Fill the screen with the page" : "Hold still for a moment");
        if (cam == null) return;
        Camera.Parameters p = cam.getParameters();
        Camera.Size s = biggest(p.getSupportedPictureSizes(), 0, 9999);
        p.setPictureSize(s.width, s.height);
        Camera.Size v = biggest(p.getSupportedPreviewSizes(), (float) s.width / s.height, 1280);
        p.setPreviewSize(v.width, v.height);
        p.setJpegQuality(97);
        choose(p, "antibanding", "50hz", p.getSupportedAntibanding());
        choose(p, "focus-mode", "continuous-picture", p.getSupportedFocusModes());
        choose(p, "flash-mode", lit ? "torch" : "off", p.getSupportedFlashModes());
        choose(p, "scene-mode", page ? "auto" : "hdr", p.getSupportedSceneModes());
        float step = p.getExposureCompensationStep();
        if (step > 0) p.setExposureCompensation(page ? Math.min(p.getMaxExposureCompensation(), Math.round(0.7f / step)) : 0);
        try { cam.setParameters(p); } catch (RuntimeException e) { Log.w("PipLens", "camera refused some settings"); }
        Log.i("PipLens", s.width + "x" + s.height + " scene " + cam.getParameters().getSceneMode() + " focus " + cam.getParameters().getFocusMode());
    }
    private static void choose(Camera.Parameters p, String key, String want, List<String> can) { if (can != null && can.contains(want)) p.set(key, want); }

    private void focus(final Runnable then) {
        if (cam == null || busy && then == null) return;
        try { cam.autoFocus(new Camera.AutoFocusCallback() { @Override public void onAutoFocus(boolean ok, Camera c) { if (then != null) then.run(); } }); }
        catch (RuntimeException e) { if (then != null) then.run(); }
    }

    private void shoot() {
        if (cam == null || busy) return;
        busy = true;
        word.setText("Hold still");
        final boolean paper = page;
        focus(new Runnable() { @Override public void run() {
            if (cam == null) return;
            cam.takePicture(null, null, new Camera.PictureCallback() { @Override public void onPictureTaken(byte[] jpg, Camera c) {
                busy = false;
                word.setText(save(jpg, paper) ? "Got it. It's on its way to the laptop." : "The phone is full, so that wasn't saved.");
                if (cam != null) { cam.startPreview(); cam.cancelAutoFocus(); }
            } });
        } });
    }

    /** Waits in the app's private folder until the laptop has it, even if that is tomorrow. */
    private boolean save(byte[] jpg, boolean paper) {
        File part = new File(getFilesDir(), "scan.part");
        try (FileOutputStream o = new FileOutputStream(part)) { o.write(jpg); }
        catch (IOException e) { part.delete(); return false; }
        return part.renameTo(new File(getFilesDir(), "scan-" + System.currentTimeMillis() + (paper ? "-1" : "-0") + ".jpg"));
    }

    @Override public void onWindowFocusChanged(boolean has) {
        if (has) view.setSystemUiVisibility(View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY | View.SYSTEM_UI_FLAG_FULLSCREEN | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                | View.SYSTEM_UI_FLAG_LAYOUT_STABLE | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION);
    }
}
