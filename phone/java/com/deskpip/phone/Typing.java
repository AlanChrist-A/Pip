package com.deskpip.phone;

import android.text.InputType;
import android.view.KeyEvent;
import android.view.View;
import android.view.inputmethod.BaseInputConnection;
import android.view.inputmethod.EditorInfo;

/** Turns whatever the phone's keyboard does into plain key presses. Nothing typed is kept. */
final class Typing extends BaseInputConnection {
    private String word = "";           // still being composed, already sent

    Typing(View v, EditorInfo e) {
        super(v, false);
        // "visible password": no suggestions, nothing learned, letters arrive one by one
        e.inputType = InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS;
        e.imeOptions = EditorInfo.IME_ACTION_NONE | EditorInfo.IME_FLAG_NO_EXTRACT_UI | EditorInfo.IME_FLAG_NO_FULLSCREEN | EditorInfo.IME_FLAG_NO_ENTER_ACTION;
    }

    private void become(String s) {
        int same = 0;
        while (same < word.length() && same < s.length() && word.charAt(same) == s.charAt(same)) same++;
        for (int i = word.codePointCount(same, word.length()); i > 0; i--) Core.type(8);
        for (int i = same; i < s.length(); i += Character.charCount(s.codePointAt(i))) Core.type(s.codePointAt(i));
    }

    @Override public boolean setComposingText(CharSequence t, int c) { become(t.toString()); word = t.toString(); return true; }
    @Override public boolean commitText(CharSequence t, int c) { become(t.toString()); word = ""; return true; }
    @Override public boolean finishComposingText() { word = ""; return true; }
    @Override public boolean deleteSurroundingText(int before, int after) { for (int i = 0; i < before; i++) Core.type(8); return true; }
    @Override public boolean performEditorAction(int a) { Core.type(10); return true; }
    @Override public boolean sendKeyEvent(KeyEvent e) {
        if (e.getAction() == KeyEvent.ACTION_DOWN) {
            if (e.getKeyCode() == KeyEvent.KEYCODE_DEL) Core.type(8);
            else if (e.getKeyCode() == KeyEvent.KEYCODE_ENTER) Core.type(10);
            else if (e.getUnicodeChar() > 0) Core.type(e.getUnicodeChar());
        }
        return true;
    }
}
