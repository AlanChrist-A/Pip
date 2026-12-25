package com.deskpip.phone;

import android.media.AudioFormat;
import android.media.AudioRecord;
import java.nio.ByteBuffer;

/** The microphone, sent to the laptop as it is heard. Nothing is kept on the phone. */
final class Voice extends Thread {
    private volatile boolean on = true;
    private final int source;
    private final Runnable failed;

    Voice(int source, Runnable failed) { super("voice"); this.source = source; this.failed = failed; start(); }

    @Override public void run() {
        android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_URGENT_AUDIO);
        int min = AudioRecord.getMinBufferSize(16000, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT);
        AudioRecord r = null;
        boolean ok = false;
        try {
            r = new AudioRecord(source, 16000, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, Math.max(min * 2, 12800));
            r.startRecording();
            ByteBuffer b = ByteBuffer.allocateDirect(1280);       // 40 ms
            for (int n; on && (n = r.read(b, 1280)) > 0; ok = true) Core.sound(b, n);
        } catch (RuntimeException e) { /* told below */ }
        if (r != null) r.release();
        if (on && !ok) failed.run();
    }

    void quit() {
        on = false;
        try { join(500); } catch (InterruptedException e) { Thread.currentThread().interrupt(); }
    }
}
