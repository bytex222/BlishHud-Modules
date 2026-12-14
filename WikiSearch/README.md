# Wiki Search

Shift + left-click an item in Guild Wars 2 to open its wiki page in your browser. It works on anything you can shift-click into chat: items in your inventory, bank and the Trading Post, rewards and skills.

Inspired by the Wiki Search feature of KenediaDev's TyrianQoL.

## How to Use

1. Hold Shift. A hint next to the cursor shows that a click will search (it hides while the cursor is over a corner icon or a Blish HUD window).
2. Left-click an item. Its wiki page opens in your browser.

To shift-click items into chat as usual, turn Wiki Search off with the Toggle Hotkey or by right-clicking its icon at the top left (or, with Turn Off on Right-Click on, by right-clicking anywhere in the game). The icon is greyed out while Wiki Search is off, and it stays off or on when Blish HUD restarts.

While Copy Item Name or Item Destruction is turned on, Wiki Search leaves shift-clicks to them.

## Settings

Left-click the Wiki Search icon at the top left to open the settings, or press **Settings** on the module's page in Blish HUD's settings. The settings are in tabs down the window's left side, ending with **Information and Help** (the version, how to use the module and troubleshooting) and **Updates** (what's new in each version). Each slider has a box to type its value in, and a **Default** button (greyed out at the default) that puts it back.

### General

Turning On and Off:

- **Enabled** (on) – turn it off to shift-click items into chat normally. It stays as you left it when Blish HUD restarts.
- **Toggle Hotkey** (unset) – turns Wiki Search on or off.
- **Turn Off on Right-Click** (off) – right-click anywhere in the game to turn Wiki Search off. Turn it back on with the Toggle Hotkey or the corner icon.

Searching:

- **Wiki Language** (Game Language) – Game Language, English, German, French or Spanish.
- **Return to the Game After Searching** (off) – switch back to Guild Wars 2 once the browser opens.

Hint:

- **Show Hint While Holding Shift** (on) – show the hint next to the cursor.
- **Hide Hint Over Blish HUD Windows** (on) – hide the hint while the cursor is over a Blish HUD window, menu or another module's panel. Always hidden over corner icons (Blish HUD's own or Blish Icon Manager's). Greyed out while Show Hint While Holding Shift is off.

Chat:

- **Overwrite Unsent Chat Text** (off) – also search when chat is already open, deleting any text you typed but didn't send. That text can't be recovered. Off: with chat open, shift-click links items into your message as usual.
- **Wait for Shift Release Before Sending** (off) – turn it on if the command goes missing or the link gets replaced.

Corner Icon:

- **Register Corner Icon** (on) – show the Wiki Search icon at the top left. Its tooltip shows the Toggle Hotkey in square brackets after its name while one is set.
- **Corner Icon Left Click Action** (Open Settings) and **Corner Icon Right Click Action** (Toggle Wiki Search) – Open Settings, Toggle Wiki Search, Open Wiki (the wiki's main page) or Nothing.

### Timing

Every wait, in the order the steps happen. Raise the one for a step that sometimes goes wrong. Each can go down to 0 ms, but below one game frame (about 16 ms at 60 FPS) keys and clicks may be missed.

Searching:

- **Wait for the Link (ms)** (60, 0–1000) – after the shift-click, for the game to open chat and put the link in it, before chat is checked. Raise it if a shift-click sometimes does nothing.
- **Wait Before Typing (ms)** (60, 0–1000) – once chat holds the link (and you've let go of Shift, with Wait for Shift Release Before Sending), before the /wiki command is typed.
- **Wait Between Key Presses (ms)** (40, 0–250) – between simulated key presses, and how long Shift or Ctrl is held for a shortcut. Raise it if the command is sometimes typed wrong.
- **Wait Before Checking the Chat Box (ms)** (200, 0–1000) – after the chat box's text is copied, before it's read. Only with chat already open; greyed out while Overwrite Unsent Chat Text is off.
- **Wait Before Restoring the Clipboard (ms)** (300, 0–2000) – after the command is sent, so the game reads it and opens the browser before your clipboard is put back.
- **Wait Before Returning to the Game (ms)** (500, 0–3000) – then before switching back to the game. Greyed out while Return to the Game After Searching is off.

## Troubleshooting

- **The command is typed wrong or not sent:** raise Wait Between Key Presses or Wait Before Typing (Timing tab), or turn on Wait for Shift Release Before Sending.
- **Nothing happens:** check that Wiki Search is on (the icon isn't greyed out), and that chat was closed when you clicked, unless Overwrite Unsent Chat Text is on.

## Install

Build `bytex.wikisearch_<version>.bhm` (see the [main README](../README.md#build)) and copy it into Blish HUD's `modules` folder (`Documents/Guild Wars 2/addons/blishhud/modules`).

## Legal

Wiki Search is an unofficial fan project. It is not affiliated with, endorsed by or sponsored by ArenaNet or NCSOFT.

© ArenaNet LLC. All rights reserved. NCSOFT, ArenaNet, Guild Wars, Guild Wars 2, GW2, Heart of Thorns, Path of Fire, End of Dragons, Secrets of the Obscure, Janthir Wilds, Visions of Eternity, and all associated logos, designs, and composite marks are trademarks or registered trademarks of NCSOFT Corporation. All other trademarks are the property of their respective owners.
