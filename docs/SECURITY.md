# Security and privacy

## What leaves the laptop

Nothing is sent to the project's author. Pip has no server and collects no usage data. It contacts these services, most of them only after you set them up:

| Service | When | What it gets |
|---|---|---|
| Notion | You add a token | Reads your to-do page, ticks and edits to-dos |
| Gmail | You add an app password | Reads unread mail. The only change it makes is marking a message read when you ask |
| Groq, Gemini, Deepgram, OpenRouter, NVIDIA, Cerebras, Ollama cloud models | You add a key or choose them | Questions, unclear commands and speech |
| Wispr Flow | You use it for voice | Your speech, through its own app |
| Hacker News, Reddit, Techmeme, The Verge, BleepingComputer, Ars Technica | News is on (the default) | An ordinary request for public headlines |
| Your own Cloudflare relay | You deploy one | Encrypted bytes it can't read |

Mail verdicts and screen text used to write prompts go only to a model on your laptop, through Ollama. If that isn't available, Pip shows a plain list instead of using the cloud. Asking a question about your screen is different: in Cloud mode, the question and what it needs from the screen go to the AI service you chose. Switch to Local for private things.

Free AI plans may use what you send to improve their models, so don't dictate anything secret.

## Where secrets are kept

Keys, tokens, the Gmail app password, the phone pairing, the phone's PIN and the relay key are encrypted for your Windows account (DPAPI) in `%APPDATA%\DeskPip`. None of them belong in this repo, and `.gitignore` blocks the usual files.

## The link to the phone

- **Encryption:** TLS 1.2. The phone accepts only the one certificate it was given at pairing.
- **Pairing:** happens over USB, with a new random 256-bit key each time. Pairing again cancels the old one.
- **Allowed commands only:** the laptop acts on a fixed list and ignores everything else.
- **Laptop locked:** no mouse, keyboard or buttons. To-dos, notes, scans and music keys still work.
- **Away from home:** a shorter list. Never the mouse, keyboard, steering, sound, microphone, clipboard or screenshots.
- **Claude Code:** the strongest thing the phone can do, because Claude can change files and run commands on the laptop. Claude Code always runs in its asking mode, and Pip passes each request to the phone without ever answering one itself. Reading files in the chat's folder, and anything you already allowed in Claude Code's own settings, happens without a question.
  - The phone can pick only from chats and folders the laptop listed.
  - Away from home, or with the laptop locked, it needs a PIN that is set on the laptop. It lasts 15 minutes after the last use. Five wrong tries shut it until the phone is used at home with the laptop unlocked. Before the PIN, the phone learns only whether Claude is working or waiting.
  - Stopping a task never needs the PIN.
  - At home with the laptop unlocked there is no PIN, because the phone can already use the mouse and keyboard there.
- **Clipboard:** copied only when you tap, and never when a password manager has marked it private.
- **Microphone:** on only after you tap Talk or Speak, hold Pip, or lend it to a call in the Den. Talking fills the screen until you end it. A lent microphone shows in the Den, works with the phone's screen off, and is taken back when the link drops.
- **Sound:** one app's sound travels inside the same encrypted link. Neither side saves it.
- **Browser tabs:** the optional extension talks to Pip on this computer only (port 47616). Pip accepts no other extension or web page there, by the `Origin` the browser sets. Another program running as you could fake that, but it could already do far more. The extension hears a tab only after you clicked its button there.
- **Workshop:** the laptop sends names, ports and states only. Never what a chat says.

## Known limits

- The phone app is built as debuggable, because pairing relies on it. Anyone with the unlocked phone and an approved USB cable can read the app's files, including its keys. If the phone is lost, use **Unpair phone** and change the relay key.
- An old phone gets no security updates. The app keeps little on it: its keys, your to-dos, the last briefing, and notes and scans waiting for the laptop. Avoid using such a phone for anything important.

## Reporting a problem

Please use GitHub's private report form if the repo's **Security** tab offers it. Otherwise open an issue that says you found something, without the details.
