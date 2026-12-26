# Architecture

```
windows/   DeskPip.exe: C# 5 on .NET Framework 4.8, no packages
phone/     PipPhone.apk: Rust and OpenGL ES in a thin Java shell
  relay/   Cloudflare Worker for use away from home (optional)
docs/
```

## Rules

1. **Light.** About 20 MB and close to 0% CPU when idle. No Electron and no bundled models. Heavy work runs on demand and is released afterwards.
2. **Free.** No paid service by default.
3. **Private.** Mail, messages and screen text are handled on the laptop unless the user chooses otherwise.
4. **Pip is an original character.** Don't redesign him towards an existing one.
5. **Builds with what Windows ships.** The compiler is `csc.exe` from .NET Framework 4.8, so the language is **C# 5**: no `?.`, `$""`, `nameof`, `out var` or tuples.
6. **Nothing irreversible unasked.** Pip never sends or deletes without being told to. Closing a window lets the app ask to save.

## Windows app (`windows/src`)

| File | Responsibility |
|---|---|
| `Program.cs` | Single-instance mutex (`Local\DeskPip.SingleInstance`), "summon" event for a second launch, TLS 1.2, starts `App` |
| `App.cs` | Wires everything: settings, mascot, orbit popup, bubble, right-click menu (dark, auto-closes on outside click/focus change, "✕ Close this menu"), 1-second housekeeping (fullscreen hide, battery alerts, reminder checks, focus timer, Notion refresh), hover messages |
| `MascotForm.cs` | Transparent click-through-except-body window sized to the **taskbar rect** (`SHAppBarMessage`), sprite render loop, drag, click/hover. **Z-order fix:** `SetWinEventHook` (foreground, minimize-end, taskbar-process reorder) → re-asserts `HWND_TOPMOST` in a ~0.5 s burst so Pip doesn't vanish behind the taskbar |
| `Sprite.cs` | Pip drawn from a 16×17 pixel map as rectangles; poses (eyes, arms, antenna bulb colour, squash/stretch, rotation, sparkles, Zzz, speed lines) |
| `Brain.cs` | Behaviour state machine: Idle, Walk, Moonwalk, Dash, Hop, Backflip, Spin, Dance, Wave, Look, Sleep, Wake, Teleport(+Out), Happy, Drag, Fall. Flags: Wander, Hovered, Frozen, Focus, Listening (wide eyes, flashing bulb), Thinking (rainbow bulb). `Perform(act)`, `Hold()` |
| `OrbitView.cs` / `OrbitForm.cs` | The click popup: per-pixel-alpha layered window (`UpdateLayeredWindow`) with 3 orbiting rounded cards (Inbox / System / Flow) that expand into panels. Inbox (Gmail, WhatsApp), System (battery, CPU, memory, uptime, **Apps ›** running-apps list → click to switch), Flow (focus timer, now-playing and media keys, then to-dos). `Theme` = Claude-desktop-like greys + orange accent |
| `Popups.cs` | Hover speech bubble, Notion setup dialog, Add-reminder dialog, dark menu colours |
| `Notion.cs` | Minimal Notion REST client (`Notion-Version: 2022-06-28`), reads to-do blocks under a page **or a single block** (from "Copy link to block" `#blockid`), nested containers, `@date` mentions → deadlines, tick-off write-back; tiny JSON parser (`Json`) |
| `Extras.cs` | `LocalReminders` (reminders.txt), `ReminderScheduler` (escalating nag intervals, persisted in reminded.txt), `FocusTimer`, `Media` (media keys + now playing: GSMTC first, then window titles incl. Spotify Web "Song • Artist") |
| `MediaSession.cs` | `#if GSMTC`: Windows Global System Media Transport Controls → title/artist/playing state for background browser tabs |
| `SysInfo.cs` | CPU via `GetSystemTimes`, power via `GetSystemPowerStatus`, memory, running apps list (Alt-Tab-like filter, icons, friendly names) |
| `Settings.cs` | `settings.ini` key=value; secrets (Notion token, API keys) DPAPI-encrypted per Windows user; autostart via HKCU Run; `rev` migrations (rev 2 = standard voice + Whisper-first; rev 3 = live hearing) |
| `Assistant.cs` | The assistant brain: hotkeys, listen/type/dictate sessions, mic → live STT / Whisper → `Parser` → step queue → actions; fast-lane AI pick/classify; smart-lane Q&A with follow-up history; selected-text grab (Ctrl+C with clipboard restore); agents (Hermes / Claude Code via `wt.exe` + PowerShell `-EncodedCommand`); learned corrections (learned.txt); command history (history.txt); TTS |
| `AssistantForm.cs` | The capsule above Pip: state label, mic-level bar, input box (typing / follow-up), reply body, buttons |
| `Commands.cs` | `Parser` (fillers, "no wait / I mean" corrections, step splitting on and/then/commas, ~20 intents, natural-language dates for reminders), `Matcher` (aliases, built-ins, sites, fuzzy scoring, search/AI URL builders) |
| `AppIndex.cs` | Installed apps via PowerShell `Get-StartApps` (Store + desktop, launch with `shell:AppsFolder\<AppID>`), .lnk fallback, cached in apps.txt (refresh > 6 h); `Txt` text utils (Norm, Levenshtein, Score) |
| `Voice.cs` | `#if !NOVOICE`: Windows SAPI recognizer (app-name command grammar + dictation, hypotheses for instant opens, wake word "Hey Pip"), `Hotkeys` (RegisterHotKey) |
| `Recorder.cs` | `MicRecorder` via winmm `waveIn` (16 kHz mono, 100 ms frames, `Chunk` event for streaming), adaptive energy `Vad` (auto-stop after a pause), WAV writer |
| `LiveStt.cs` | WebSocket live speech-to-text: `GeminiLive` (gemini-3.5-transcribe-live, en-IN, customVocabulary = app names) and `DeepgramLive` (nova-3, keyterms). Interim words → early actions; Done/Failed events; Whisper fallback |
| `Ai.cs` | OpenAI-compatible chat client (Groq, Ollama local/cloud, Gemini OpenAI endpoint, Cerebras, custom) with history; gpt-oss `reasoning_effort: low` on Groq/Cerebras; Groq Whisper transcription with vocabulary prompt; provider presets |
| `AiSetupForm.cs` | "AI & voice setup" dialog: fast/smart lanes (+Test), voice options, live-hearing engine, keys, shortcuts, accuracy, voice style/preview, agents |
| `Tts.cs` | `Speaker`, switched off (`SpeechEnabled = false`: Pip never speaks): standard Windows voice by default (prefers en-IN, then en-GB/en-US, female first), optional Gemini TTS (30 voices, cached clips), offline "pip"/"robot" effects; stops on popup close / Esc / click / new command |
| `Native.cs` | Win32 P/Invoke helpers |
| `AssistantV5.cs` | (v5, partial `Assistant`) "call X" via `tel:` / WhatsApp (3 s cancel window, contacts.txt); R3 co-worker: window title + selection + UIA visible text → **local** model writes the prompt → opens Gemini/Claude/ChatGPT/Perplexity with `?q=` + clipboard copy |
| `LocalAi.cs` | (v5, R6) Ollama native `/api/chat` client for private content: localhost-only, refuses `:cloud` models, `keep_alive:0`, `think:false` (retries without), `num_ctx 4096`, `num_thread` = setting (3), Ollama processes lowered to BelowNormal while generating, auto-starts `ollama serve` hidden; `Net.Get` helper |
| `Notifications.cs` | (v5) `Sqlite` (winsqlite3.dll P/Invoke, no exec), `NotifDb` (copies wpndatabase.db + -wal to a temp folder, reads WhatsApp / Phone Link toasts, deletes the copy), `Toast` (texts, buttons, `scenario="incomingCall"`), `CallWatcher` (FileSystemWatcher on the Notifications folder, 600 ms debounce) |
| `Gmail.cs` | (v5, R2) hand-written IMAP over `SslStream` with an app password: `EXAMINE INBOX`, `UID SEARCH X-GM-RAW "is:unread after:<epoch>"` (+ categories → promos), `BODY.PEEK` headers + first 6 KB of text, RFC 2047 / base64 / QP / multipart snippet |
| `News.cs` | (v5, R5) HN Algolia (24 h, >100 pts), Reddit JSON → RSS fallback (JSON is 403 without login), Techmeme / Verge / BleepingComputer / Ars RSS+Atom; clusters same story across outlets, scores points + comment velocity + outlets + hot keywords + editor pick, max count-2 from one source; fast-lane one-liners |
| `Briefing.cs` | (v5) triggers (`SystemEvents` Resume / SessionUnlock / startup, 20–25 s delay, collapsed), runs on a worker thread, 2 h quiet re-check via briefed.txt ids, card UI, local verdicts; incoming-call card + UIA Answer/Decline (PhoneExperienceHost → ShellExperienceHost → Win+N notification center); `Contacts` |
| `CardForm.cs` | (v5) small non-activating card, **Extras-panel size 200×196 logical px** (popups never grow, content scrolls inside), rows/sections/buttons, wheel scroll |
| `UiAuto.cs` | (v5) `#if UIA`: visible text (Document TextPattern visible ranges → Text names), `Press(processHint, names)` via InvokePattern; every call on a worker thread with a time limit |
| `Personal.cs` | (v5.1) `Vault` (detect from %APPDATA%\obsidian\obsidian.json; writes only in `<vault>\Pip`), `DailyLog` (Pip/Daily), `Usage` (usage.tsv + history.txt opens), `AppSampler` (foreground app once a minute, flush every 30 min), `Notes` (Pip/Notes), `Workspaces` (Pip/Workspaces.md `## name` + `- app/site/music/focus/guard:`), `Routines` (clusters first-start times ±45 min on ≥3 days → Pip/Routines.md, suggestions), `FocusGuard` (whole-word match of distractions / focus-music list + allowlist, 2 min throttle) |
| `VaultSearch.cs` | (v5.1) local semantic search: chunks notes (~1000 chars by heading), `nomic-embed-text` via `/api/embed` (`search_document:`/`search_query:` prefixes), index on disk `vault-index.bin` (loaded only per query; incremental by mtime), cosine + keyword boost, keyword fallback; `Answer()` = top-5 chunks → local model |
| `AssistantPersonal.cs` | (v5.1, partial `Assistant`) remember / recall / workspaces (start, save, end) / "this song is fine" / plan / wind-down card |
| `BriefSetupForm.cs` | (v5) "Briefing, private AI & calls" dialog: local model picker (installed models) + Test, threads, auto-start; briefing triggers/sources; Gmail + Test; news sources; calls; live-warm |
| `PhoneLink.cs` | (v5.3) `PhoneLink` (pairing via adb run-as, discovery on UDP/TCP 47615 (the last proven address is kept in `phone-ip.txt`, since a sleeping phone misses broadcasts), state push once a second, allow-listed commands), `PhoneInput` (mouse + driving keys, released if the phone goes quiet), `AgentWatch` (read-only: newest `~/.claude/projects/*/*.jsonl` line → work / wait / done / quiet; only the folder name and state leave it). `PhoneOps`: changes made on the phone (add/tick/edit to-do, timer, mail read), each with an id, confirmed (`did`) only after Notion/Gmail accepted it and remembered in `phone-done.txt`, so nothing is lost or done twice. `RelayStream`/`AwayLoop`: the same TLS conversation through the Cloudflare relay (`phone/relay`, address + key DPAPI-encrypted in `phone-relay.dat`); `AwayOk` is the allow-list for remote use (never mouse, keys, steering, screenshots). While the laptop is locked: no music title, no mouse, keys or buttons; to-dos and the briefing are still sent because the phone keeps its own copy |
| `SignalBox.cs` | (v5.3) Claude Code from the phone. Runs the user's `claude.exe -p` with stream-json both ways, one process per message, always `--permission-mode manual` with `--permission-prompt-tool stdio`; permission requests and questions go to the phone and Pip never answers one itself. `box` lines up: look, go, lever, pick, cord, pin, clear. The phone names a chat id or a folder number from Pip's own list, never a path. An answer counts only for the request id on show. `--fork-session` when the chat is open here (`~/.claude/sessions`). Away or locked needs the PIN (`phone-pin.dat`, DPAPI, 15 min, 5 tries); until then only the bare state is sent |
| `PhoneScan.cs` | (v5.3) pictures from the phone: `scan` size, `part` base64, `scanned` id page; 12 MB cap, must arrive whole; `Page` divides out the local paper brightness. Saves to `%USERPROFILE%\Pictures\Pip` (not the special folder, which OneDrive may sync) |
| `PhoneMic.cs` | (v5.3) the phone's microphone for Wispr: `mic` 1/2/0/-1 and `pcm` (16 kHz mono, base64) → `WavePlayer` into VB-CABLE's "CABLE Input"; Wispr hears "CABLE Output" as the communications microphone, borrowed only while talking (old one noted in `phone-mic.txt`, put back at the end, on exit and at the next start). The user ends the sentence (120 s cap); `said` number + 1 sent / 0 failed / 2 nothing heard tells the phone how it went. The block says `wispr` when it is usable and `mic` while listening; no `mic` within 3 s and the phone switches to its own speech service; no words from Wispr and it rests 5 minutes. For commands Pip's box must be in front, else nothing is recorded or kept |
| `AppSound.cs` | (v5.3) Core Audio by hand: per-app sessions with volume and mute, and recording of one process (`VAD\Process_Loopback`, no driver) |
| `PhoneSound.cs` | (v5.3) one app's sound on the phone: records it, sends `aud` (48 kHz stereo, 20 ms, base64) between blocks, and keeps the app at volume 0.001 here. Muting would silence the recording too; the recording has the volume squared × 1.914 (measured), which `Pack` undoes. Old volumes in `phone-volume.txt`, borrowed microphones in `phone-mics.txt`, both put back at the end and at the next start. `earmic` lends the phone's microphone through VB-CABLE |
| `TabSound.cs` + `brave/` | (v5.3) single browser tabs: an unpacked extension captures one tab (`tabCapture`, which silences it locally) and sends 20 ms pieces to `ws://localhost:47616/pip/`. Only its own `Origin` is accepted; the ID is fixed by `key` in the manifest. The browser demands one click per tab first |
| `Activity.cs` | (v5.3) the Workshop's `job` lines: chats (a Stop button in the visible tab, through UI Automation), long jobs, downloads, listening ports, VS Code tunnels. Read every 4 s, only while the phone shows that board |
| `AudioDevices.cs` | (v5.3) default sound device lookup and switch (undocumented `IPolicyConfig`; failure means fallback) |

### From voice to action
1. **Wispr Flow** (default): holding `Ctrl+M` holds Caps Lock, which is Wispr's shortcut. Wispr types into Pip's box.
2. **Pip's own microphone** (the other *Voice input* choice): Gemini Live or Deepgram hears words as they come, Groq Whisper is the backup, and Windows' own recogniser works offline.
3. `Parser` splits the sentence into steps. An exact app name opens while you are still talking. Anything unclear goes to the fast AI.

### Data files (`%APPDATA%\DeskPip`)
`settings.ini` (secrets encrypted), `reminders.txt`, `reminded.txt`, `apps.txt`, `learned.txt`, `history.txt`, `usage.tsv`, `vault-index.bin`, `briefed.txt`, `contacts.txt`, `phone-ip.txt`, and the encrypted phone pairing, relay and PIN files.

## Phone app (`phone/src`)

| File | Responsibility |
|---|---|
| `lib.rs` | The app loop, touch, rooms and what each button does |
| `house.rs` | Draws the house, Pip and the boards |
| `gfx.rs` | One batch of quads, and the phone's own font |
| `link.rs` | The encrypted link to the laptop and what it says |
| `away.rs` | The same link through the relay |
| `signal.rs` | The signal box: Claude Code from the phone, drawn as a railway |
| `keep.rs` | What survives without the laptop: to-dos, notes, timer, briefing |
| `scan.rs` | Sends scanned pages in parts |
| `sound.rs` | The laptop's sound on its way to the speaker; skips ahead when it falls behind |
| `aim.rs` | The air mouse: compass and gravity to pointer movement, smoothed |
| `java/` | Only what Java must do: window, sensors, camera, keyboard, speech, background service |

**The link.** The phone listens on port 47615 and the laptop dials it. The laptop sends a block of tab-separated lines between `begin` and `end` once a second. The phone sends one command per line. Changes made on the phone carry an id and stay on the phone until the laptop confirms them, so nothing is lost or done twice.

## Build and test

```powershell
windows\build.bat          # build and start Pip (closes a running one)
windows\build-check.ps1    # build a separate copy and run the phone link tests
phone\build.ps1            # build PipPhone.apk
```

`windows/tests/V5Tests.cs` covers commands, briefings and mail. The Rust tests run on an ARM phone. [`fake_laptop.py`](PHONE.md#tests) tests the phone app with invented data.

## Conventions

- Never block the UI thread on network or AI work. Use `ThreadPool` or `Task` and come back with `app.Ui(...)`.
- Features that need extra Windows metadata (WinRT, UI Automation) compile behind an `#if` symbol with a fallback build, like `GSMTC`.
- Every feature can be switched off in Settings. Heavy ones run only on demand.
- Log what the user did to `history.txt`. Never log secrets or message bodies.
- New popups reuse `CardForm` at 200×196 and scroll inside.
- A new command is a `Kind` value, a parser rule in `Commands.cs` (specific rules before general ones) and a case in `ExecuteCore`.
- A new phone command is refused away from home until it is added to `AwayOk`.

## Tried or rejected

- **Jev** (TypeSafe decision model): fast, but paid and sign-ups paused. **Laya** (open Jev-like): Apache-2.0, but
  ~800 MB + PyTorch, ~7 s load on CPU, near-random zero-shot on many-option choices → not worth it yet.
- **jev-computer-use** (MIT, Windows, Python): ideas ported (step splitting, filler/correction cleanup, candidate
  narrowing, confidence gating, window-verified launches) instead of running it (paid Jev + heavy Python).
- **Local speech models** (faster-whisper, Vosk, sherpa-onnx Indian-English zipformer): too inaccurate or too heavy
  on a laptop CPU compared to Groq/Gemini cloud.
- **Cerebras**: fastest output but trial only (card, $5, 5 req/min) → optional provider, not default.
- **Groq free models**: `llama-3.1-8b-instant` not accessible on the free tier → `openai/gpt-oss-20b`.
- **Gemini API image generation**: no free tier → use the Gemini web app with a prefilled prompt.
- Wispr-Flow-like open-source tools (Handy, OpenWhispr, whisper-local, VoiceTypr…) are fast mainly on Macs / NVIDIA
  GPUs; Pip's cloud route is better on an ordinary laptop. Ideas to borrow: pre-roll buffer, snappier pause, a
  user-editable commands file.
