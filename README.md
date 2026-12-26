<p align="center"><img src="docs/images/pip.png" width="96" alt="Pip, an orange pixel robot with an antenna"></p>
<h1 align="center">Pip</h1>
<p align="center">A tiny robot that lives in your Windows taskbar, takes commands, and turns an old Android phone into his house.</p>

![Pip's house on the phone: a cutaway with a workshop, study, inbox, garage, den and trackpad room](docs/images/house.png)

Pip has two halves. Either the laptop app works alone, or you add the phone.

- **[On Windows](windows/)**, Pip walks along the taskbar, opens apps, answers questions, reminds you of deadlines, and briefs you on mail and news. C#, no packages, built by the compiler that ships with Windows. About 20 MB of memory when idle.
- **[On the phone](phone/)**, each room of the house does a job: watch your Claude Code sessions, tick off to-dos, move the mouse, steer a game, scan a page, answer a call. Rust and OpenGL ES in a thin Java shell, under 1 MB.

| | |
|---|---|
| ![Study: to-dos on a split-flap board](docs/images/study.png) | ![Roof: laptop stats and buttons](docs/images/roof.png) |
| ![A briefing on the board](docs/images/briefing.png) | ![Slides: big Back and Next buttons](docs/images/slides.png) |

Every name and message in these pictures is invented.

## What Pip does

**On the laptop**
- **Commands:** hold `Ctrl+M` and talk, or press `Ctrl+Alt+K` and type. "Open Notion and search YouTube for lofi", "remind me to call the bank in 20 minutes".
- **Deadlines** from Notion and your own reminders, more often as they get closer.
- **Briefings** when you open the lid: unread mail, who messaged, and the day's tech news.
- **Notes and routines** kept as plain files in your Obsidian vault.
- **Private things stay private:** mail and screen text go only to a small model on your own laptop.

**On the phone**
- **Workshop:** what the laptop is busy with: Claude Code sessions, chats still answering, builds, downloads and local servers. The phone buzzes when Claude needs you, while its screen is on.
- **Signal box:** use Claude Code on the laptop from the phone. Claude is a train; when it needs permission it stops at a red signal, and you pull a lever to allow or refuse.
- **Study, Den, Inbox:** to-dos, focus timer, music and briefings.
- **Sound:** move one app's sound, one browser tab, or a whole call to the phone and its earphones.
- **Trackpad and Garage:** mouse, air mouse, keyboard, slide remote and a steering wheel you can rearrange.
- **Tap Talk and speak.** Scan a page to the laptop. Answer a call. Say "find vivo" and it rings, if its screen is on.
- **Laptop off?** To-dos, notes, the timer and the last briefing keep working, and sync later.
- **Away from home?** An optional Cloudflare relay carries the same encrypted link. It can't read what passes through.

## Get started

**Laptop** (Windows 10 or 11, nothing to install):

1. [Download this repo](https://github.com/AlanChrist-A/Pip/archive/refs/heads/main.zip) and put it somewhere permanent.
2. Double-click `windows\build.bat`. It builds `DeskPip.exe` and starts Pip.
3. Look at your taskbar. Right-click Pip for settings.

Speech, AI answers, Notion and Gmail are optional, and each needs its own setup. See the [user guide](windows/README.md).

**Phone** (optional): follow [Set up the phone](docs/PHONE.md).

## Docs

| | |
|---|---|
| [User guide](windows/README.md) | Every command, setting and feature |
| [Set up the phone](docs/PHONE.md) | Build, install, pair, and the optional relay |
| [Security and privacy](docs/SECURITY.md) | What leaves your laptop, and how the link is protected |
| [Architecture](docs/ARCHITECTURE.md) | How the code fits together, and the rules it follows |
| [Phone design](phone/DESIGN.md) · [Product notes](docs/PRODUCT.md) | Why it looks and behaves the way it does |

## Status

A personal project, built for one laptop and one phone (a vivo Y21L on Android 5.1). The phone app needs Android 5 or later on a 32-bit ARM capable phone, and has only been tried on that one.

Not tried in real use yet: Wispr Flow through the phone's microphone, answering a real call from the phone, and steering in a real game.

There is no licence yet, so all rights are reserved.
