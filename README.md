# DPS Meter — Seven Deadly Sins: Origin (ACT plugin)

Plugin for **Advanced Combat Tracker (ACT)** that shows damage, healing and damage taken in 7DS Origin, in an MMORPG-style overlay.

🇧🇷 [Leia em português](README.pt-BR.md)

## ⚠️ Disclaimers
- **Unofficial project**, not affiliated with Netmarble or the owners of *The Seven Deadly Sins*.
- Third-party tools may violate the game's Terms of Service. **Use at your own risk**; there is no guarantee against bans.
- Game updates can break the plugin at any time.
- The game does not send other players' names outside dungeons, so they show as "Player 1234".
- Don't use the plugin to expose or shame other players.
- AI tools were used in the development of this project.

## How it works
- **Passively** reads the game's network traffic (it never touches the game's process, memory or files).
- Captures with **pktmon**, the packet monitor built into Windows 10 (2004+) and 11: it sees the traffic **before the firewall** and needs nothing installed (64-bit ACT).
- Decodes the hits, splits them by player/hero/skill and sends them to ACT and the overlay.
- **DPS / HEAL / TANK** tabs, encounters split by time without dealing damage, fight history (kept after restarting ACT), and **Game (dark)**, **Game (light)** and **Classic** themes. English and Portuguese.
- Copy the result to chat/Discord, hide other players' names, pick/reorder columns and sort by clicking a header, 10 s DPS and a per-second fight graph.
- Hero icons: put your own images (e.g. `Lancelot.png`) in the icons folder (Menu › Hero icons folder); without them the overlay shows initials.

## Quick start
1. Install ACT and run it **as administrator** (needed for the capture).
2. ACT › Plugins › add `SDSOriginPlugin.dll`.
   - Use `Advanced Combat Tracker.exe` (64-bit), not `ACTx86.exe`: pktmon only exists in 64-bit.
   - If nothing from the game shows up: **7DS Origin** tab › **Restart capture**.
3. Play in windowed or borderless fullscreen. **Hold ALT** to click the overlay; **Ctrl+Shift+M** shows/hides it.

## Layout
- `act-plugin/Core` — capture, decoding and fight model.
- `act-plugin/Plugin` — ACT plugin, overlay and themes.
- `act-plugin/Replay` — tests a `.pcap` capture without the game.
