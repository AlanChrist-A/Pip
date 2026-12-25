package com.deskpip.phone;

import android.app.Activity;
import android.content.BroadcastReceiver;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.hardware.Sensor;
import android.hardware.SensorEvent;
import android.hardware.SensorEventListener;
import android.hardware.SensorManager;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaRecorder;
import android.net.wifi.WifiManager;
import android.opengl.GLSurfaceView;
import android.os.Bundle;
import android.provider.Settings;
import android.speech.RecognitionListener;
import android.speech.RecognizerIntent;
import android.speech.SpeechRecognizer;
import android.view.HapticFeedbackConstants;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;
import android.view.inputmethod.InputMethodManager;
import java.nio.ByteBuffer;
import java.util.ArrayList;
import javax.microedition.khronos.egl.EGLConfig;
import javax.microedition.khronos.opengles.GL10;

public final class Main extends Activity implements GLSurfaceView.Renderer, SensorEventListener {
    private GLSurfaceView view;
    private SensorManager sensors;
    private boolean still;
    private int width;
    private WifiManager.WifiLock wifi;
    private SpeechRecognizer mic;
    private boolean dim;
    private Voice voice;
    // Always on while charging; on battery the phone's own screen timeout applies.
    private final BroadcastReceiver power = new BroadcastReceiver() { @Override public void onReceive(Context c, Intent i) {
        if (i.getIntExtra("plugged", 1) != 0) getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        else getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
    } };

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        startService(new Intent(this, Ears.class));
        rung(getIntent());
        still = Settings.Global.getFloat(getContentResolver(), Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f;
        sensors = (SensorManager) getSystemService(SENSOR_SERVICE);
        view = new GLSurfaceView(this) {
            @Override public boolean onTouchEvent(MotionEvent e) {
                int a = e.getActionMasked(), i = e.getActionIndex();
                if (a == MotionEvent.ACTION_DOWN) requestUnbufferedDispatch(e);     // don't save moves up for the next frame
                if (a == MotionEvent.ACTION_MOVE) {
                    for (int p = 0; p < e.getPointerCount(); p++) Core.touch(1, e.getPointerId(p), e.getX(p), e.getY(p));
                } else if (a == MotionEvent.ACTION_DOWN || a == MotionEvent.ACTION_POINTER_DOWN) {
                    Core.touch(0, e.getPointerId(i), e.getX(i), e.getY(i));
                } else if (a == MotionEvent.ACTION_UP || a == MotionEvent.ACTION_POINTER_UP) {
                    Core.touch(2, e.getPointerId(i), e.getX(i), e.getY(i));
                } else if (a == MotionEvent.ACTION_CANCEL) {
                    Core.touch(3, 0, 0, 0);
                }
                return true;
            }
            @Override public boolean onCheckIsTextEditor() { return true; }
            @Override public InputConnection onCreateInputConnection(EditorInfo e) { return new Typing(this, e); }
            @Override public boolean onKeyPreIme(int k, KeyEvent e) {
                if (k == KeyEvent.KEYCODE_BACK && e.getAction() == KeyEvent.ACTION_UP) Core.typed();
                return false;
            }
        };
        view.setFocusable(true);
        view.setFocusableInTouchMode(true);
        view.requestFocus();
        getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_NOTHING | WindowManager.LayoutParams.SOFT_INPUT_STATE_HIDDEN);
        wifi = ((WifiManager) getSystemService(WIFI_SERVICE)).createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "pip.fast");
        view.setEGLContextClientVersion(2);
        view.setPreserveEGLContextOnPause(true);
        view.setRenderer(this);
        setContentView(view);
    }

    private void keyboard(boolean show) {
        InputMethodManager m = (InputMethodManager) getSystemService(INPUT_METHOD_SERVICE);
        if (show) m.showSoftInput(view, 0); else m.hideSoftInputFromWindow(view.getWindowToken(), 0);
    }

    @Override protected void onNewIntent(Intent i) { rung(i); }

    // Shows over the lock screen only while the phone is being looked for.
    private void rung(Intent i) {
        int f = WindowManager.LayoutParams.FLAG_SHOW_WHEN_LOCKED | WindowManager.LayoutParams.FLAG_TURN_SCREEN_ON;
        if (i.getBooleanExtra("ring", false)) getWindow().addFlags(f); else getWindow().clearFlags(f);
    }

    @Override protected void onStop() {
        rung(new Intent());
        super.onStop();
    }

    @Override protected void onResume() {
        super.onResume();
        view.onResume();
        registerReceiver(power, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
        sensors.registerListener(this, sensors.getDefaultSensor(Sensor.TYPE_ACCELEROMETER), SensorManager.SENSOR_DELAY_FASTEST);
        wifi.acquire();        // no Wi-Fi naps while Pip is on screen
    }

    @Override protected void onPause() {
        unregisterReceiver(power);
        sensors.unregisterListener(this);
        wifi.release();
        keyboard(false);
        if (mic != null) { mic.destroy(); mic = null; tell(4, ""); }
        if (voice != null) { quiet(); tell(4, ""); }
        Core.typed();
        Core.touch(3, 0, 0, 0);
        view.onPause();
        super.onPause();
    }

    @Override public void onWindowFocusChanged(boolean has) {
        if (has) view.setSystemUiVisibility(View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY | View.SYSTEM_UI_FLAG_FULLSCREEN | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                | View.SYSTEM_UI_FLAG_LAYOUT_STABLE | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION);
    }

    @Override public void onBackPressed() { if (!Core.back()) super.onBackPressed(); }

    @Override public void onSurfaceCreated(GL10 g, EGLConfig c) { }
    @Override public void onSurfaceChanged(GL10 g, int w, int h) { width = 0; }
    @Override public void onDrawFrame(GL10 g) {
        int w = view.getWidth(), h = view.getHeight();
        if (w < h) return;                  // opened from the portrait lock screen, still turning
        if (w != width) { width = w; Core.init(w, h, still); }
        final int f = Core.frame();
        final boolean dark = (f & 32) != 0;
        if ((f & ~32) == 0 && dark == dim) return;
        dim = dark;
        view.post(new Runnable() { @Override public void run() { act(f, dark); } });
    }

    private void act(int f, boolean dark) {
        WindowManager.LayoutParams p = getWindow().getAttributes();
        float want = dark ? 0.01f : WindowManager.LayoutParams.BRIGHTNESS_OVERRIDE_NONE;
        if (p.screenBrightness != want) { p.screenBrightness = want; getWindow().setAttributes(p); }
        if ((f & 1) != 0) view.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY);
        if ((f & 6) != 0) keyboard((f & 2) != 0);
        ClipboardManager c = (ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
        if ((f & 8) != 0) {
            StringBuilder s = new StringBuilder();
            for (int i = 0, ch; (ch = Core.clip(i)) >= 0; i++) s.appendCodePoint(ch);
            c.setPrimaryClip(ClipData.newPlainText("Pip", s));
        }
        if ((f & 16) != 0) {
            ClipData d = c.getPrimaryClip();
            tell(1, d == null || d.getItemCount() == 0 ? "" : String.valueOf(d.getItemAt(0).coerceToText(this)));
        }
        if ((f & 1024) != 0) quiet();
        if ((f & 512) != 0) send();
        if ((f & 64) != 0) listen();
        if ((f & 128) != 0 && mic != null) mic.cancel();
        if ((f & 256) != 0) startActivity(new Intent(this, Lens.class));
    }

    private static void tell(int what, String s) {
        int n = Math.min(s.length(), 2000);
        for (int i = 0; i < n; i += Character.charCount(s.codePointAt(i))) Core.text(what, s.codePointAt(i));
        Core.text(what, -1);
    }

    /** The microphone, sent to the laptop as it is heard. Nothing is kept on the phone. */
    private static final class Voice extends Thread {
        volatile boolean on = true;
        @Override public void run() {
            android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_URGENT_AUDIO);
            int min = AudioRecord.getMinBufferSize(16000, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT);
            AudioRecord r = null;
            boolean ok = false;
            try {
                r = new AudioRecord(MediaRecorder.AudioSource.VOICE_RECOGNITION, 16000, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, Math.max(min * 2, 12800));
                r.startRecording();
                ByteBuffer b = ByteBuffer.allocateDirect(1280);       // 40 ms
                for (int n; on && (n = r.read(b, 1280)) > 0; ok = true) Core.sound(b, n);
            } catch (RuntimeException e) { /* told below */ }
            if (r != null) r.release();
            if (on && !ok) tell(4, "");
        }
    }
    private void send() { quiet(); voice = new Voice(); voice.start(); }
    private void quiet() {
        if (voice == null) return;
        voice.on = false;
        try { voice.join(500); } catch (InterruptedException e) { Thread.currentThread().interrupt(); }
        voice = null;
    }

    /** The phone's own speech service. It hears one sentence and stops by itself. */
    private void listen() {
        if (!SpeechRecognizer.isRecognitionAvailable(this)) { tell(4, ""); return; }
        if (mic == null) {
            mic = SpeechRecognizer.createSpeechRecognizer(this);
            mic.setRecognitionListener(new RecognitionListener() {
                private void pass(int what, Bundle b) {
                    ArrayList<String> r = b.getStringArrayList(SpeechRecognizer.RESULTS_RECOGNITION);
                    String s = r == null || r.isEmpty() ? "" : r.get(0);
                    if (what == 2 && s.isEmpty()) what = 4;
                    tell(what, s);
                }
                @Override public void onResults(Bundle b) { pass(2, b); }
                @Override public void onPartialResults(Bundle b) { pass(3, b); }
                @Override public void onError(int e) { tell(4, ""); }
                @Override public void onReadyForSpeech(Bundle b) { }
                @Override public void onBeginningOfSpeech() { }
                @Override public void onRmsChanged(float v) { }
                @Override public void onBufferReceived(byte[] b) { }
                @Override public void onEndOfSpeech() { }
                @Override public void onEvent(int t, Bundle b) { }
            });
        }
        mic.startListening(new Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH)
                .putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM)
                .putExtra(RecognizerIntent.EXTRA_LANGUAGE, "en-IN")
                .putExtra(RecognizerIntent.EXTRA_CALLING_PACKAGE, getPackageName())
                .putExtra(RecognizerIntent.EXTRA_PARTIAL_RESULTS, true));
    }

    @Override public void onSensorChanged(SensorEvent e) { Core.tilt(e.values[0], e.values[1], e.values[2]); }
    @Override public void onAccuracyChanged(Sensor s, int a) { }
}
