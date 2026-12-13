# Waypoint Paste

Press a hotkey, or click the waypoint icon at the top left, to whisper a waypoint's chat link to your own character. The link shows up in chat, ready to click to travel or to share.

Inspired by the Waypoint Paste feature of KenediaDev's TyrianQoL.

## How to Use

1. Shift-click a waypoint on the world map to put its chat code in chat, and copy it (or keep the default, `[&BCAJAAA=]`).
2. Left-click the Waypoint Paste icon to open the settings, and paste the code into **Waypoint Chat Code**.
3. Set **Paste Waypoint Hotkey**, or right-click the icon. Close chat first.

If you've copied a waypoint, point of interest or vista code, that one is whispered instead.

To have the link clicked for you, turn on **Auto-Click Chat Link**, send a whisper once, hover over its link in chat and press **Set Click Position Hotkey**. Set it again if you move or resize chat.

Chat stays on the whisper channel afterwards, so a message you type next also goes to yourself, unless Switch to /s After Whisper is on.

## Settings

Left-click the Waypoint Paste icon at the top left to open the settings, or press **Settings** on the module's page in Blish HUD's settings. The settings are in tabs down the window's left side, ending with **Information and Help** (the version, how to use the module and troubleshooting) and **Updates** (what's new in each version). Each slider has a box to type its value in, and a **Default** button (greyed out at the default) that puts it back.

### General

Pasting:

- **Paste Waypoint Hotkey** (unset) – whispers the waypoint. Works in game with chat closed.
- **Waypoint Chat Code** (`[&BCAJAAA=]`) – the waypoint to whisper. Shift-click a waypoint on the map to get its code.
- **Use Copied Waypoint First** (on) – if you've copied a waypoint, point of interest or vista code, whisper that instead.

Chat:

- **Overwrite Unsent Chat Text** (off) – if chat holds text you typed but didn't send, delete it and send the whisper. That text can't be recovered. Off: stop and leave your text in chat.
- **Switch to /s After Whisper** (off) – switch chat back to /s afterwards, so your next message isn't whispered to yourself.

Corner Icon:

- **Register Corner Icon** (on) – show the Waypoint Paste icon at the top left. Its tooltip shows the Paste Waypoint Hotkey in square brackets after its name while one is set.
- **Corner Icon Left Click Action** (Open Settings) and **Corner Icon Right Click Action** (Paste and Click Waypoint) – Open Settings, Paste Waypoint, Paste and Click Waypoint (clicks the link only while Auto-Click Chat Link is on) or Nothing.

### Auto-Click

Auto-Click:

- **Auto-Click Chat Link** (off) – click the link in chat once the whisper is sent, then put the cursor back.

Click Position:

- **Set Click Position Hotkey** (unset) – hover over the whisper's link in chat and press this to save where to click.
- **Click Position X / Y** (0, 0: not set) – where the link is clicked; type to fine-tune.
- **Show Click Position** (off) – always mark the click position with a crosshair, to check it's over the link.

### Timing

Every wait, in the order the steps happen. Raise the one for a step that sometimes goes wrong.

Whisper:

- **Wait Before Typing (ms)** (20, 0–1000) – after chat opens, before anything is typed into it. Raise it if the start of the whisper is sometimes missing.
- **Wait Between Key Presses (ms)** (30, 0–250) – between typed keys, and how long Ctrl is held for Ctrl+V, Ctrl+A and Ctrl+C. Raise it if the whisper is sometimes typed wrong.
- **Wait Before Checking the Chat Box (ms)** (20, 0–1000) – after the chat box's text is copied, before it's checked: first for text you hadn't sent, then that the whisper was typed right. Raise it if you're told the whisper wasn't typed correctly when it looked fine.
- **Wait Before Reopening Chat (ms)** (60, 0–1000) – after the whisper is sent, before chat is opened again to switch back to /s. Used only while Switch to /s After Whisper is on (greyed out otherwise).

Auto-Click:

- **Wait Before Clicking (ms)** (981, 0–3000) – once the whisper is sent, the cursor moves onto the link's spot and rests there this long, for the whisper to show up in chat, before clicking. Raise it if the click happens before the whisper is there.
- **Hold Click For (ms)** (60, 0–1000) – how long the button is held down, and the wait after it's let go before your cursor is put back.

## Install

Build `bytex.waypointpaste_<version>.bhm` (see the [main README](../README.md#build)) and copy it into Blish HUD's `modules` folder (`Documents/Guild Wars 2/addons/blishhud/modules`).

## Legal

Waypoint Paste is an unofficial fan project. It is not affiliated with, endorsed by or sponsored by ArenaNet or NCSOFT.

© ArenaNet LLC. All rights reserved. NCSOFT, ArenaNet, Guild Wars, Guild Wars 2, GW2, Heart of Thorns, Path of Fire, End of Dragons, Secrets of the Obscure, Janthir Wilds, Visions of Eternity, and all associated logos, designs, and composite marks are trademarks or registered trademarks of NCSOFT Corporation. All other trademarks are the property of their respective owners.
