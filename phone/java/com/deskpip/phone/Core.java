package com.deskpip.phone;

import java.nio.ByteBuffer;

final class Core {
    static { System.loadLibrary("pip"); }
    static native void listen();                 // opens the link, or opens it again after rest()
    static native void rest();                   // closes the link and stops every thread until listen()
    static native int next();                    // blocks: 0 stop ringing, 1 ring, 2 Claude needs you, 3 Claude finished, 4 the laptop came or went, 5 play(), 6 lent() changed, 8 Claude needs a yes, 9 the run from this phone finished, 10 it failed
    static native boolean busy();                // a focus timer, the laptop's sound or a lent microphone: reasons to go on with the screen off
    static native void hushed();
    static native int play(ByteBuffer b);        // fills it with the laptop's sound, 48 kHz stereo 16 bit; blocks; 0 = over
    static native boolean lent();                // the laptop is using this phone's microphone
    static native void init(int w, int h, boolean still);
    static native int frame();                 // 1 tick, 2 open keyboard, 4 close it, 8 copy clip(), 16 read the clipboard, 32 dark (while set), 64 listen, 128 that was all, 256 camera, 512 send the microphone, 1024 stop sending it, 2048 start turn(), 4096 stop it, 8192 throw away what was heard
    static native void touch(int kind, int id, float x, float y);   // 0 down, 1 move, 2 up, 3 cancel all
    static native void type(int ch);            // a character; 8 backspace, 10 enter
    static native void typed();                  // the keyboard was closed
    static native int clip(int i);               // text to put on this phone's clipboard, by character; -1 ends
    static native void text(int what, int ch);   // the other way: 1 clipboard, 2 heard, 3 hearing, 4 heard nothing, 5 can't listen; -1 ends
    static native void sound(ByteBuffer b, int n);   // 16 kHz mono, 16 bit; b must be direct
    static native void tilt(float x, float y, float z);
    static native void turn(float x, float y, float z, int sure);     // the compass, for the air mouse; sure: Android's accuracy, 0 to 3
    static native void level(float db);          // how loud the voice is, from the speech service
    static native boolean back();              // false: nothing left to close
}
