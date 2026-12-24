# Product

<!-- impeccable:product-schema 1 -->

## Platform

android

## Stack

Phone: a Rust library drawing with OpenGL ES, inside a thin Java shell for what only Java can reach (window, sensors, camera). Laptop: the existing DeskPip app, C# 5 on .NET Framework 4.8 with no packages. The user chose Rust.

## Users

One person: the owner of the laptop and the phone, at their desk most of the time and sometimes away from it with the laptop still on.

## Product Purpose

PipPhone turns an old vivo Y21L into DeskPip's second screen and remote. Success means a glance at the phone answers "is Claude still building, is it waiting for me, and what is next?", and the phone can stand in for the mouse.

## Positioning

The phone shows what is actually happening on this laptop. When Pip hammers in the workshop, a coding agent really is working.

## Operating Context

- The phone sits in landscape on a desk, usually plugged in, on the same home Wi-Fi as the laptop.
- It is also picked up and held as a trackpad, a steering wheel, a microphone and a scanner.
- Away from home it reports status and accepts a few safe commands.

## Capabilities and Constraints

- vivo Y21L: 854x480 at 60 Hz, Snapdragon 410, 899 MB of usable memory, Android 5.1.1, OpenGL ES 3.0.
- The gyroscope is simulated in software. Steering uses the accelerometer's gravity reading.
- Landscape and full screen only.
- Runs as a normal app first. Becoming the home screen is a later decision.
- The phone's system is unpatched and unencrypted, so it keeps little: its pairing and relay keys, the to-do list, the last briefing, and notes, changes and scans still waiting for the laptop.
- Pip stays light: about 20 MB and near zero CPU when idle, with no paid services.
- Pip does not walk between the laptop and the phone.

## Brand Commitments

- Pip keeps his current look: the orange pixel robot with an antenna and a visor.
- The home view is Pip's house, a side-on cutaway where each room is a function.
- Entering a room shows a split-flap departure board.
- Pip never speaks aloud.

## Product Principles

- Show the real state or say it is unknown.
- Movement reports something.
- Private content stays on the laptop.
- One tap to enter, one tap to leave.

## Accessibility & Inclusion

Readable at arm's length on a small, low-density screen. Honours Android's "remove animations" setting.
