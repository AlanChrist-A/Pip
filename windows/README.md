# DeskPip v5.3: a tiny orange desk buddy (and voice assistant) for your taskbar

Pip is a pixel blob-robot that lives **inside your taskbar strip** (never above it), wanders, does tricks,
reminds you about deadlines, and opens a mini assistant when you click it.

- **Hover** over Pip and it stops to say something (tips, your next deadline, battery, CPU...).
- **Left-click** Pip and three mini cards orbit out above it:
  - **Inbox**: unread Gmail and today's WhatsApp messages, if you turned them on.
  - **System**: battery, CPU, memory and uptime. **Apps ›** lists every open app; click one to jump to it.
  - **Flow**: a focus timer and media controls, then your Notion to-dos and reminders by deadline. Click one to tick it off, `+` adds one.

  Click a card to expand it; click it again or press **×** / **Esc** to shrink it. Keys **1 2 3** pick a card.
  Click anywhere else to close.
- **Drag** Pip left or right to move it.
- **Right-click** for Open Pip, New reminder, Start focus timer, Do a trick, **Settings**, Snooze 30 min,
  and **Close DeskPip**.

**Talk to Pip.** Hold **Ctrl+M** and speak, or press **Ctrl+Alt+K** and type.
See section 0 below.

Footprint: about 15–25 MB RAM and roughly 0% CPU while idle. Animations run at 30–60 fps only while something is moving.

---

## New in v5.3: Pip on your phone

An old Android phone becomes Pip's house, a second screen beside your laptop.

- **Pair once:** install PipPhone, plug the phone in over USB, right-click Pip → Settings → **Pair phone over USB**. After that it's wireless. **Unpair phone** in the same place cancels the phone's key.
- **Rooms:** Workshop (what the laptop is busy with), Study (to-dos, tap to tick), Den (focus timer, music), Inbox (message counts, "Brief me now"), Roof (laptop stats; lock, screenshot, mute), Trackpad, Garage (steering wheel).
- **"Find vivo"** or **"find my phone"** makes it ring while its screen is on. Tap its screen to stop it. It can't ring with the screen off, because Pip is shut down there.
- The phone buzzes when Claude needs you or finishes, while its screen is on.
- **Keyboard:** in the Trackpad room, tap **Keyboard** to type on the laptop with the phone's own keyboard, plus Esc, Tab, Ctrl, Alt, Win and arrows.
- **Briefings:** when one is ready, Pip says so on the phone. Tap the bubble to read it. Tap an email's **Mark read** to mark it read in Gmail.
- **Laptop off:** to-dos (add, tick, hold to edit), the focus timer and the last briefing keep working. Changes wait on the phone and sync when the laptop is back, into Notion if you use it.
- **Away from home:** the phone reaches the laptop through your own Cloudflare relay (Settings → *Reach my phone away from home*). You can see everything, change to-dos, run the timer and music, ask for a briefing, use Claude Code with your PIN, and lock the laptop. Mouse, keyboard, steering and screenshots work at home only. The relay can't read what passes through it.
- While the laptop is locked, the phone still shows your to-dos and the last briefing, but can't use the mouse, keyboard or buttons. Music keys still work.
- **Workshop:** Claude Code and Codex sessions, whether ChatGPT, Claude or Gemini is still answering, long builds and downloads, local servers with their port, and VS Code tunnels. A chat shows only while its tab is the one in front in its window.
- **Claude Code from the phone (the signal box):** tap the railway under the house. The board lists the Claude Code chats on this laptop. Tap one to read Claude's last words, then **Speak** or **Type**. The last rows start a new chat in one of those folders. While Claude works, a train runs. When it needs permission, the signal turns red: read the request, then pull the lever down to allow or push it up to refuse. Pull the cord to stop. At the end you get a ticket with the time, steps and files changed.
  - Sign in once on the laptop: open a terminal and run `claude auth login`.
  - Away from home, or with the laptop locked, it asks for a PIN. Set it in right-click → Settings → **Set a PIN to use Claude away from home**. Five wrong tries shut it until you use it at home with the laptop unlocked.
  - It runs one task at a time. A chat that is open on the laptop is continued as a copy. Claude Code still skips the question for reading files in that folder and for anything you already allowed in its own settings.
  - The laptop must stay on with the lid closed: set Windows' lid action to *Do nothing*. Pip keeps it awake only while Claude works.
  - Turn it all off in Settings → *Use Claude from my phone*.
- **Bring sound here:** in the Den, tap **Sound** and choose an app. Its sound plays from the phone, through earphones if they are plugged in, and that app goes quiet on the laptop while everything else there carries on. **Microphone for calls** lends the phone's microphone to the call too (needs VB-CABLE, and the call app's microphone on its default choice). **Send back** returns both. Home Wi-Fi only. Two tabs of one browser count as one app, and a video's picture runs slightly ahead of its sound.
- **One browser tab on the phone, the rest on the laptop** (Spotify there, Google Meet here): add Pip's small extension once. In Brave open `brave://extensions`, switch on **Developer mode**, choose **Load unpacked** and pick the `brave` folder next to `DeskPip.exe`. Pin its button. Click it once on a tab to allow that tab; after that the phone can take it and send it back by itself. The browser asks for that click again when the tab is reopened. Chrome and Edge should work the same way.
- **Steering:** tilt the phone, or tap **Set up** to steer by touching the wheel, add a handbrake (Space), change how far it turns, switch between arrow keys and WASD, and drag every control where you want it.
- **Air mouse:** in the Trackpad room, tap **Air** and hold the phone upright. Point it to move the pointer, swipe to scroll, and use the Left and Right buttons (hold one to drag). If the phone asks for it, draw a big 8 in the air: that sets its compass, which pointing relies on. If pointing still drifts, switch **Point** to **Lean**.
- **Talk to Pip:** tap **Talk** (or hold Pip), speak, then tap **Send** or **Throw away**. Pauses don't end it; two minutes does. The phone then says whether it was sent, and waits for Pip's answer. **Speak** in the Trackpad room does the same and types where your cursor is. When Wispr Flow is running and [VB-CABLE](https://vb-audio.com/Cable/) is installed, Wispr hears the phone's microphone. Otherwise Google's speech service on the phone does the work, and with the laptop off what you say becomes a note. Wispr's microphone must stay on its automatic choice, because Pip points Windows' *communications* microphone at the cable while the phone talks and puts it back afterwards.
- **Notes and scans:** in the Study, **Note** saves to Obsidian (Pip/Notes) and **Scan** opens the camera. Pages are cleaned up and saved in `Pictures\Pip` on the laptop, then removed from the phone. Both wait on the phone if the laptop is off.
- **Roof:** start coding mode, and copy the clipboard either way. Only when you tap; text a password manager marks private is never sent.
- **Slides:** in the Trackpad room, **Slides** gives big Back and Next halves, Start, Black and a timer.
- **Calls:** a call that Pip announces on the laptop also fills the phone, with Answer and Decline.
- **Face down** starts the focus timer, and picking the phone up pauses it. Turn it off in the Den. After two idle minutes between 23:00 and 06:00 the phone becomes a dim clock.
- **Battery:** when the phone's screen goes off, Pip closes its connection after 5 seconds and nothing of it runs. Unlock the phone and Pip is back where you left it, if it was on screen. Until then the phone can't ring, buzz or show alerts. Three things you started keep going with the screen off: a focus timer, the laptop's sound, and a microphone lent to a call. While charging, the screen stays on for as long as Pip is showing. After a restart, open the app yourself.
- Talking, clipboard, scans, slides, coding mode and answering calls work only on your home Wi-Fi.

## New in v5.1: Pip learns you (with Obsidian)

Pip keeps its "brain" in your Obsidian vault, inside its own **Pip** folder (auto-detected; change it in
right-click → Settings → *Briefing, private AI & calls…*). Everything is plain markdown and stays on your PC.

- **Daily log** (`Pip/Daily/<date>.md`): what you asked Pip and which apps you spent time in (sampled once a
  minute from the window in front; dictated text and AI answers are never written).
- **Private notes:** "Pip, **remember** the locker code is in my blue notebook" → a note in `Pip/Notes`.
  Later: "**what did I say about** the locker code?", "**search my notes for** exam dates". Pip searches your
  **whole vault** with a small local search model (`nomic-embed-text`, ~270 MB) and answers with your local
  model, naming the note it used (button: *Open note*). No search model? It falls back to keyword search.
- **Routines** (`Pip/Routines.md`): what Pip has learned from your history (e.g. "coding mode around 21:00,
  5 of the last 14 days") and where your screen time goes. Rewritten daily, so you can always see what it believes.
- **Workspaces** (`Pip/Workspaces.md`): open your apps and say "**save this as coding mode**". Then
  "**coding mode**" opens it all. Add `site:`, `music:`, `focus:` lines in Obsidian. When you usually start a
  workspace, Pip offers it ("Your usual time: start coding mode?").
- **Focus guard:** during a focus timer or a work workspace, YouTube/Instagram in front, or music that isn't
  focus music (lofi, noise, ambient, instrumental…), gets Pip's "eyes" look and a nudge. Say
  "**this song is fine**" to allow what's playing. "**I'm done working**" / "**stop coding mode**" turns it off.
- **Only when you ask:** "**what should I do now?**" / "plan my evening" (picks one task from your to-dos with
  the local model) and "**wrap up my day**" (open/overdue to-dos, focus minutes, screen time, unsaved windows,
  restart hint, Lock PC button).

## New in v5

**Instant commands.** "Open Notion" / "close Spotify" now happen while you're still talking: an exact, unique app
name fires on the first words Pip hears, a plain command ends after ~0.5 s of quiet (questions still get 1.1 s),
and when everything already ran Pip closes the popup straight away (no "UNDERSTANDING…"). The live connection
stays warm for a minute after each command so a quick follow-up starts faster. Every voice command's
hotkey-to-action time is logged in Command history as `[latency]`.

**Welcome-back briefing.** When you open the lid, unlock, or start Pip (each switchable), Pip waits ~20 s for
Wi-Fi and shows a small card (same size as the Extras card; scroll inside it):
- **WhatsApp:** who messaged and how many (names + counts only), read from Windows' own notification list.
  Only messages that popped up while the PC was on are seen. No unofficial WhatsApp access is ever used.
- **Phone (Phone Link):** texts and missed calls, same way.
- **Gmail:** unread mail since last time, read-only (never marked as read). Promotions/social are just counted;
  for each real email your **private local model** writes a one-line "open or skip" verdict.
- **Tech news (once a day):** the 5 most "internet-breaking" stories from Hacker News, Techmeme, The Verge,
  BleepingComputer, Ars Technica and Reddit, one punchy line each. Click a line to open it.
- Nothing new? "Inbox zen. Nothing waiting for you." It won't repeat within 2 hours unless something new arrived.
- Ask any time: **"brief me"**, **"what did I miss"**, **"what's new in tech?"**, or right-click → *Brief me now*.

**Screen-aware co-worker.** Select text (or just have the page open) and say what you need. Pip reads the
window (selection + visible text), writes a good prompt **on your PC with the local model**, opens the right
tool with it filled in (it usually sends by itself), and copies it as a backup:

| Say | Opens |
|---|---|
| "make an image for this section", "create a poster for this" | Gemini (image) |
| "make a video about this" | Gemini (video) |
| "draw a diagram / flowchart / mind map of this" | Claude |
| "make slides / a quiz / flashcards from this" | Gemini |
| "write an email / reply / LinkedIn post about this" | ChatGPT |
| "research this", "fact-check this" | Perplexity |
| "ask Claude / ChatGPT / Gemini to … this …" | that AI |

**Calls (Phone Link).** Incoming calls show Pip's own silent card with **Answer / Reject / Ignore** (Pip presses
Phone Link's own buttons; best effort). WhatsApp Desktop calls too (experimental). Say **"call Mom"** to dial
through Phone Link (3-second cancel window), or **"call Rahul on WhatsApp"** (experimental). Numbers live in
`contacts.txt` (right-click → Settings → Edit contacts): one per line, `Mom = +91 98765 43210`.
For a silent laptop: Settings → System → Notifications → Phone Link → sound and banners off (keep
"show in notification center" on). For "call …", set Phone Link as the default app for TEL links.

**Private AI on this PC.** Personal things (email verdicts, screen prompts) only go to a small model running in
Ollama on your laptop: default `qwen3.5:2b-q4_K_M` (1.9 GB, needs a recent Ollama). Change it any time in
right-click → Settings → **Briefing, private AI & calls…** (the list shows your installed models; **Test**
checks it). It loads only while working, unloads right after, runs at low priority on 3 of your 4 cores, and
Pip starts Ollama quietly if needed. If the model isn't available, Pip just shows the plain list (nothing private
is sent to the cloud instead). Get the model once: `ollama pull qwen3.5:2b-q4_K_M`.

**Gmail setup:** turn on 2-Step Verification on your Google account, create an app password
(myaccount.google.com/apppasswords), then paste your address and the 16-letter password in
*Briefing, private AI & calls…* and press **Test**. It's encrypted for your Windows account.

## 0. The assistant (v4)

**Start a command**
- **Ctrl+M**: hold it and talk, then let go. Press it twice quickly to talk hands-free, and once more to stop.
  Pip's antenna blinks while it listens, and Esc cancels.
- **Ctrl+Alt+K**: type a command or question instead.
- **"Hey Pip"**: optional wake word (right-click → Settings → Wake word). It listens all the time, which costs a little CPU.
- Change the shortcuts in right-click → Settings → **AI & voice setup…**

**Things you can say or type**

| Say | What happens |
|---|---|
| "open spotify", "launch vs code", "open github.com", "go to youtube" | Opens the app or site |
| "open notion and search youtube for lofi beats" | Runs both steps; the first starts while you're still talking |
| "switch to chrome", "close this", "close whatsapp", "minimize this" | Window control (closing never force-kills: unsaved work still asks to save) |
| "search amazon for usb c hub", "play lofi on youtube", "google best pizza near me" | Web and app searches (Spotify search opens in the Spotify app) |
| "pause", "next song", "volume up", "mute" | Media and volume keys |
| "type hello world and press enter", "type see you soon in whatsapp" | Types into the app you were using |
| "remind me to submit the math assignment by 22nd october", "remind me to call mom in 20 minutes" | Adds a reminder (same reminder system as the Flow card) |
| "add a to-do buy groceries" | Adds a to-do |
| "start a focus timer for 45 minutes", "stop focus" | Focus timer |
| "what's my battery", "cpu", "what time is it" | Quick status, shown in Pip's box |
| "lock the screen", "take a screenshot" | System actions |
| "what is the difference between RAM and storage" | Answered by your **smart AI** (Nemotron) in the capsule, with buttons to continue in Claude / ChatGPT / Gemini |
| "ask gemini to explain kalman filters", "ask chatgpt …", "ask claude …" | Opens that AI with your prompt filled in (it's also copied, so press Ctrl+V if the box is empty) |
| "hermes, clean up my downloads folder", "use claude code to fix the build in deskpip", "agent …" | Hands the job to **Hermes Agent** or **Claude Code** in a new terminal. With no agent named, Pip asks which one |

You can say "no wait, I mean …" mid-sentence and Pip uses the correction. Fillers like "um" and "please" are ignored.

**How it stays fast and light**
- Hearing uses **Windows' built-in speech recognizer**: free, offline, already installed. It's loaded only when you
  first talk and unloaded after 10 quiet minutes (unless the wake word is on).
- Commands like "open X" are handled by plain code instantly. The **fast lane** (Groq, free) is only asked when Pip
  isn't sure which app you meant, or for commands it doesn't recognise.
- Full sentences can be re-transcribed by **Groq Whisper** (free) for accuracy when you add a Groq key.
- Questions go to the **smart lane**, by default your **Nemotron 3 Super via the Ollama app** (no key needed while
  Ollama is running and signed in). If it fails or hits its quota, Pip falls back to the fast lane and tells you so.

**One-time AI setup** (right-click Pip → Settings → **AI & voice setup…**)
1. **Fast lane:** keep "Groq (free, fastest)". Create a free key at **console.groq.com → API Keys** (no card needed),
   paste it in **Key**, then click **Test**.
2. **Smart lane:** keep "Ollama app on this PC" with model `nemotron-3-super:cloud` (or `nemotron-3-ultra:cloud`).
   Ollama must be running. You can also choose "Ollama Cloud (direct)" with an ollama.com key and model `nemotron-3-super`.
3. **Voice:** paste the same Groq key under "Groq key (for Whisper)" for better transcription of full sentences.
4. **Agents:** install Hermes Agent and/or Claude Code first. Defaults: `hermes chat -q "{task}"` and `claude "{task}"`.
   Set a working folder (e.g. your projects folder). Configure Hermes' own model with `hermes model`
   (it supports Ollama Cloud) before the first run.

**How Pip hears you**

Pick one in AI & voice setup → *Voice input*:
1. **Wispr Flow (default):** needs the Wispr Flow app running, with its shortcut left on Caps Lock. Pip presses it for you.
2. **Groq Whisper / Gemini Live:** Pip listens through his own microphone. Choose this if you don't have Wispr Flow.

With the second choice, *Live hearing* decides who does the work:
- **Gemini Live (free key):** your voice streams to Google while you talk, with your app names as vocabulary.
  A lone "open Spotify" fires as soon as the words settle.
- **Groq Whisper (backup):** if Gemini is unavailable, over quota, or returns nothing, the same recording is
   sent to Whisper large-v3 automatically. You'll see "(…: using Whisper instead)" in the popup.
- **Deepgram Nova-3 (optional):** pick it under *Live hearing* if you prefer it. It needs a key from
   console.deepgram.com, which comes with a one-time $200 free credit (no card).

With Pip's own microphone, the thin orange bar is your mic level. Pip stops when you pause (~1 s), or press the talk shortcut again to finish,
or Esc to cancel. Note that Google may use free-tier audio to improve its models, so don't dictate anything private.

**Setup:** AI & voice setup → paste your free **Gemini key** (aistudio.google.com → Get API key) in the
*Pip's voice* section, set **Live hearing** to *Gemini Live*, and keep your **Groq key** as the backup.

**Dictation (free Wispr Flow): Ctrl+Alt+D**
Click into any text box (WhatsApp, Word, browser…), press Ctrl+Alt+D, speak, and pause. Pip types what you said,
tidied up by the fast AI (punctuation, "um"s, "no wait, I mean…" corrections). Your clipboard is restored afterwards.

**Follow-ups and selected text**
- After Pip answers a question, ask a follow-up: click the box and type, or press the talk shortcut.
- Select text in any app, then say or type **"summarize this"**, **"explain this"**, **"translate this to Tamil"**,
  **"rewrite this more politely"** or **"reply to this"**. Pip copies the selection and works on it.

**Pip learns.** When Pip asks "which one did you mean?" and you click an app, it remembers that name for next time.
(Settings → Forget learned app names to reset.) Everything you said and what Pip did is in Settings → **Command history**.

**Pip never speaks.** Answers, briefings and reminders are shown as text.

**If voice doesn't work**
- "No English speech recognizer is installed": go to Settings → Time & language → Speech → add an English
  speech pack, then try again.
- Check that Windows can use your microphone: Settings → Privacy & security → Microphone → allow desktop apps.
- Windows' recognizer is good with commands but weaker with long free-form sentences. Adding the Groq key fixes most of that.

**Privacy:** "open / switch / close / media" commands never leave your laptop. Questions, unclear commands and
(with a Groq key) full-sentence audio are sent to the AI services you configured. Free tiers may use what you send
to improve their models, so don't dictate passwords or private details.

## 1. Build and run (one time, about 10 seconds)

1. Extract the zip somewhere permanent, e.g. `C:\Users\<you>\Documents\DeskPip`.
   **Updating from v1?** Extract over the old folder (or anywhere you like). Your settings, Notion token
   and position are kept.
2. Double-click **`build.bat`**. It closes any running Pip, compiles `DeskPip.exe` with the C# compiler
   built into Windows, adds a Start Menu shortcut and starts Pip.
3. Look at your taskbar.

> If SmartScreen says "Windows protected your PC" for the .bat, click **More info → Run anyway**.

## 2. Starting it again

- It **starts automatically with Windows** (on by default; toggle it in Settings).
- Press **Win**, type **DeskPip**, press Enter.
- Or double-click **`DeskPip.exe`** in the folder.

## 3. Deadlines and reminders

Pip collects deadlines from two places:

- **Notion:** inside a to-do, type `@` and a date, e.g. `Math assignment @22 Oct 2026` or `@tomorrow 5pm`.
  A date alone means "by the end of that day"; a date with a time means that exact time.
- **Pip:** click `+` in the Flow card (or right-click → New reminder).

Pip reminds you more often as the deadline gets closer:

| Time left | Pip reminds you |
|---|---|
| more than 7 days | once a day |
| 2–7 days | every 12 hours |
| 1–2 days | every 6 hours |
| 6–24 hours | every 2 hours |
| 1–6 hours | every 30 min |
| 10–60 min | every 10 min |
| last 10 min | every 3 min (with a chime) |
| overdue | every 2 hours, up to 3 days |

Ticking the item off stops the reminders. To turn reminders off entirely, go to right-click →
Settings → **Deadline reminders**. Pip also stays quiet while it's hidden for a full-screen app or snoozed,
and catches up afterwards.

## 4. Focus timer and media

- **Focus:** set the length with − / + (5–120 min), then press play. While the timer runs Pip stops wandering
  and sits with you. When time's up it dances and tells you to take a break.
- **Media:** the buttons send the normal media keys, so they work with Spotify, YouTube in a browser,
  Media Player, VLC and so on. "Now playing" comes from Windows' own media sessions (the same info as the volume
  pop-up), so it sees YouTube / Spotify Web even in a background browser tab. If that isn't available on your PC,
  `build.bat` says so and Pip falls back to reading window titles.

## 5. Settings (right-click Pip → Settings)

| Option | What it does |
|---|---|
| Start with Windows | Auto-start on/off |
| Wander along the taskbar | Off = Pip stays in one spot |
| Hover messages | Hover speech bubble on/off |
| Deadline reminders | All deadline reminders on/off |
| Low-battery alerts | Warnings at 20% and 10% on battery |
| Hide during full-screen apps | Pip disappears during full-screen video or games |
| Hide completed to-dos | Only show unticked items |
| Notion setup… | Connect or disconnect Notion |

## 6. Connect your Notion to-do page

1. Right-click Pip → Settings → **Notion setup…**
2. **Open the Notion developer portal** → **Personal access tokens** → **New token** → pick the
   **Notion API** capability → **Create** → copy the token (it starts with `ntn_`).
   - If your workspace blocks personal tokens, create an **internal connection** in the developer portal
     instead, copy its token, then on your to-do page click **•••** → **Add connections** → pick it.
3. In Notion, open your to-do page → **Share → Copy link**.
4. Paste both and click **Test & Save**.

The token is stored encrypted (Windows DPAPI) in `%APPDATA%\DeskPip\settings.ini`. Your own reminders are in
`reminders.txt` in the same folder. What else Pip can connect to is listed in [Security and privacy](../docs/SECURITY.md).

## 7. Uninstall

Double-click **`uninstall.bat`**, then delete the folder.

## Notes

- Pip sits on the taskbar of your **main monitor**, with the taskbar at the bottom.
- The orbit cards draw only themselves (no rectangle around them). Clicks on the empty space between them
  go through to whatever is underneath.
