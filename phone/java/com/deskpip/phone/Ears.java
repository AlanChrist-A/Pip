package com.deskpip.phone;

import android.app.Notification;
import android.app.PendingIntent;
import android.app.Service;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.media.AudioManager;
import android.media.MediaPlayer;
import android.media.RingtoneManager;
import android.net.wifi.WifiManager;
import android.os.Handler;
import android.os.IBinder;
import android.os.PowerManager;
import android.os.Vibrator;

/** Keeps the link open with the screen off, so "find vivo" and Claude's alerts still arrive. */
public final class Ears extends Service {
    private final Handler ui = new Handler();
    private final Runnable quiet = new Runnable() { @Override public void run() { hush(); } };
    // On battery with nobody to talk to, the phone may sleep. Awake all night it lost 9% an hour.
    private final Runnable settle = new Runnable() { @Override public void run() {
        Intent b = registerReceiver(null, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
        boolean up = b == null || b.getIntExtra("plugged", 1) != 0 || Core.busy();
        if (!up && cpu.isHeld()) { cpu.release(); wifi.release(); }
    } };
    private final BroadcastReceiver power = new BroadcastReceiver() { @Override public void onReceive(Context c, Intent i) { soon(); } };
    private MediaPlayer bell;
    private int volume;
    private WifiManager.WifiLock wifi;
    private PowerManager.WakeLock cpu;

    @Override public void onCreate() {
        Intent open = new Intent(this, Main.class);
        startForeground(1, new Notification.Builder(this).setSmallIcon(getResources().getIdentifier("pip_small", "drawable", getPackageName()))
                .setContentTitle("Pip is listening for your laptop").setPriority(Notification.PRIORITY_MIN)
                .setContentIntent(PendingIntent.getActivity(this, 0, open, 0)).build());
        wifi = ((WifiManager) getSystemService(WIFI_SERVICE)).createWifiLock(WifiManager.WIFI_MODE_FULL, "pip");
        cpu = ((PowerManager) getSystemService(POWER_SERVICE)).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "pip");
        Core.listen();
        IntentFilter f = new IntentFilter(Intent.ACTION_POWER_CONNECTED);
        f.addAction(Intent.ACTION_POWER_DISCONNECTED);
        f.addAction(Intent.ACTION_SCREEN_OFF);
        registerReceiver(power, f);
        soon();
        Thread t = new Thread("events") {
            @Override public void run() {
                while (true) {
                    final int e = Core.next();
                    ui.post(new Runnable() { @Override public void run() { event(e); } });
                }
            }
        };
        t.setDaemon(true);
        t.start();
    }

    // Awake at once on any change; asleep again after a minute without a reason, so a short drop can reconnect.
    private void soon() {
        ui.removeCallbacks(settle);
        if (!cpu.isHeld()) { cpu.acquire(); wifi.acquire(); }
        ui.postDelayed(settle, 60000);
    }

    private void event(int e) {
        soon();
        if (e == 4) return;
        Vibrator v = (Vibrator) getSystemService(VIBRATOR_SERVICE);
        if (e == 0) hush();
        else if (e == 1) ring(v);
        else {
            v.vibrate(e == 2 ? new long[] {0, 180, 120, 180} : new long[] {0, 90}, -1);
            if (e == 2) RingtoneManager.getRingtone(this, RingtoneManager.getDefaultUri(RingtoneManager.TYPE_NOTIFICATION)).play();
        }
    }

    private void ring(Vibrator v) {
        hush();
        startActivity(new Intent(this, Main.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK).putExtra("ring", true));
        v.vibrate(new long[] {0, 500, 300}, 0);
        AudioManager am = (AudioManager) getSystemService(AUDIO_SERVICE);
        volume = am.getStreamVolume(AudioManager.STREAM_ALARM);
        am.setStreamVolume(AudioManager.STREAM_ALARM, am.getStreamMaxVolume(AudioManager.STREAM_ALARM), 0);
        bell = new MediaPlayer();
        try {
            bell.setAudioStreamType(AudioManager.STREAM_ALARM);
            bell.setDataSource(this, RingtoneManager.getDefaultUri(RingtoneManager.TYPE_RINGTONE));
            bell.setLooping(true);
            bell.prepare();
            bell.start();
        } catch (Exception x) { /* no ringtone set: the vibration and flashing screen still run */ }
        ui.postDelayed(quiet, 60000);
    }

    private void hush() {
        ui.removeCallbacks(quiet);
        if (bell == null) return;
        bell.release();
        bell = null;
        ((AudioManager) getSystemService(AUDIO_SERVICE)).setStreamVolume(AudioManager.STREAM_ALARM, volume, 0);
        ((Vibrator) getSystemService(VIBRATOR_SERVICE)).cancel();
        Core.hushed();
    }

    @Override public int onStartCommand(Intent i, int flags, int id) { return START_STICKY; }
    @Override public IBinder onBind(Intent i) { return null; }
    @Override public void onDestroy() { hush(); unregisterReceiver(power); ui.removeCallbacks(settle); if (wifi.isHeld()) wifi.release(); if (cpu.isHeld()) cpu.release(); super.onDestroy(); }
}
