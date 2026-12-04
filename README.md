# DPS Meter for Seven Deadly Sins: Origin (ACT plugin, beta)

A plugin for **Advanced Combat Tracker (ACT)** that shows damage, healing and damage taken in an MMO-style overlay.

🇧🇷 [Leia em português](README.pt-BR.md)

## ⚠️ Read first
This is a **beta** and an unofficial fan project, not affiliated with Netmarble. Third-party tools may go against the game's Terms of Service, so **use it at your own risk**. Game updates can break it. AI tools were used to build it. Please don't use it to shame other players.

## What it does
It reads the game's network traffic passively, without touching the game's memory or files, and shows DPS, healing and damage taken per player or hero, with a per-skill breakdown, fight history and a graph. Capture uses **pktmon**, which comes with Windows 10 (2004+) and 11, so there's nothing else to install. Outside dungeons the game doesn't send other players' names, so they show up as "Player 1234".

## Setup
1. Download the zip from [Releases](https://github.com/gappyn/7dso-act-dps-meter/releases).
2. Run `Advanced Combat Tracker.exe` (64-bit, not `ACTx86.exe`) **as administrator**.
3. In ACT › Plugins, add `SDSOriginPlugin.dll`.
4. Play in windowed or borderless mode. Hold **ALT** to click the overlay and press **Ctrl+Shift+M** to show or hide it.

If nothing shows up, open the **7DS Origin** tab in ACT and click **Restart capture**.
