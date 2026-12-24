# Set up the phone

You need the [laptop app](../README.md#get-started) running first, an Android phone (5.0 or later), and a USB cable for the first pairing.

## 1. Install the tools

- [Rust](https://rustup.rs), then `rustup target add armv7-linux-androideabi`
- A Java JDK, with `java` and `javac` on your PATH
- The Android SDK in its usual place (`%LOCALAPPDATA%\Android\Sdk`), with build-tools, platform-tools, one platform and the NDK

## 2. Build and install

On the phone, turn on **Developer options → USB debugging**, plug it in and accept the prompt. Then:

```powershell
cd phone
.\build.ps1 -Install
```

The first build makes `debug.keystore`, the key that signs your copy. Keep it safe and out of Git. Without it you have to uninstall the app before you can update it.

## 3. Pair

With the cable still in, right-click Pip → **Settings → Pair phone over USB**. After that the link is wireless whenever both are on the same Wi-Fi.

The laptop calls the phone, so Windows needs no firewall change. The phone listens on port 47615.

Some phones, vivo included, stop apps from starting after a restart. Allow Pip to autostart in the phone's own manager app, or open Pip once after each restart.

## Optional: use it away from home

This needs a Cloudflare account and [Node.js](https://nodejs.org). Without it, everything works on home Wi-Fi only.

1. Deploy the relay:

   ```powershell
   cd phone\relay
   npx wrangler deploy
   ```

2. Make a long random key and give it to the relay. `KEY` is the name it looks for, and wrangler asks you to paste the value:

   ```powershell
   npx wrangler secret put KEY
   ```

3. Tell Pip the address (without `https://`) and the same key. Run this in Windows PowerShell, from the `windows` folder:

   ```powershell
   $pip = [Reflection.Assembly]::LoadFrom("$PWD\DeskPip.exe").GetType('DeskPip.PhoneLink')
   $pip.GetMethod('SaveRelay').Invoke($null, @((Read-Host 'Relay address'), (Read-Host 'Relay key')))
   ```

4. Restart Pip and turn on **Settings → Reach my phone away from home**. The phone learns the address the next time it connects at home.

To check the relay, set `PIP_KEY` to the key and run `node test.mjs wss://<your relay address>`. This briefly disconnects a phone that is using it.

## Optional: Wispr Flow through the phone's microphone

Install [VB-CABLE](https://vb-audio.com/Cable/) on the laptop and keep Wispr Flow running, with its microphone on the automatic choice. Without them the phone uses its own speech service.

## Tests

`phone/tests/fake_laptop.py` plays a pretend laptop with invented data and saves screenshots of every room. It replaces the pairing, so pair the real laptop again afterwards. The `ring` scene is loud.
