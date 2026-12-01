# Inventory Cleanup

See what to do with every item in your bags, shared slots, bank and material storage, and why: deposit, stack, use to unlock, open, sell to a merchant or on the Trading Post, take the upgrades out, salvage, refine, delete or keep. In its own window, a copy of your storage with a step-by-step walkthrough, or as colours on the game's own inventory.

The advice is worked out from data, not from item lists typed in by hand, so it keeps up with new items:

- **The GW2 API:** item types, rarities, flags (account bound, can't be salvaged, can't be sold, bulk use) and merchant prices; Trading Post prices; what material storage holds; which recipes refine an item; which items unlock miniatures, novelties, gliders, mail carriers, finishers and outfits; which collections want which items; the Legendary Armory's limits.
- **Your API key:** every slot of every character's bags, your shared slots, bank and material storage; with the unlocks permission, which recipes, dyes, skins and other unlocks you already have, and what's in your Legendary Armory; with the progression permission, which collections you've finished.
- **The official wiki** (its Semantic MediaWiki data): what salvaging gives, festival items, items that can't be got again, Mystic Forge and Homestead recipes that use an item, and what's in containers. Optional (**Use the Wiki's Data**).

Its rules follow zwei2stein's [gw2stacks](https://github.com/zwei2stein/gw2stacks) and MetaForge's Inventory Cleanup.

*Inventory Cleanup is a fan project, not made or endorsed by ArenaNet or NCSOFT.*

## How to Use

1. Add an API key with the **account**, **characters** and **inventories** permissions in Blish HUD's settings (API Keys), and allow Inventory Cleanup to use it. Allow **unlocks** and **progression** too, for advice on unlock items and collection items.
2. Left-click the Inventory Cleanup icon at the top left (or press **Open Window Hotkey**) to open the window.
3. **Walkthrough** lists everything to do, a step for each kind of advice, in order: deposit, stack, use to unlock, add to collections, open or use, sell to a merchant, take upgrades out, salvage, sell on the Trading Post, refine, delete, and items used in play. Each step says how, lists the items by where they are and what they're worth, and has a **Done** box. Click an item to see it in its place.
4. Pick a character, **Shared Slots**, **Bank** or **Material Storage** on the left to see it laid out as in the game. Hover an item for its advice, why, and its prices. Click the coloured chips at the top to show only some advice (click again to show all), or type in the search box.
5. Right-click an item for **Always Keep**, **Set Advice** (choose it yourself), **Reset Advice**, **Copy Chat Link** and **Open Wiki**. Your choice is used for the item wherever you have it, and listed in the settings' **Kept Items** tab.
6. Right-click the icon (or press **Toggle Display in Inventory Hotkey**) to turn on **Display in Inventory**, then open your inventory in game.

The GW2 API updates your bags every few minutes, so very recent changes may not show yet. Press **Refresh** to read them again.

### The advice

| Advice | When |
|---|---|
| Deposit | A crafting material outside material storage, with room for it there. |
| Stack | The same item in several part stacks across characters, shared slots and the bank, that would take fewer slots together. Only for items you keep. |
| Use to Unlock | A recipe sheet, dye, skin, miniature, novelty, outfit, glider, mail carrier or finisher you haven't unlocked; bag slots, bank tabs and other expansions; a legendary for your Legendary Armory. |
| Add to Collection | An item a collection you haven't finished still needs. |
| Open or Use | A container, or something you use up in bulk (luck, karma, currencies). |
| Sell to Vendor | Junk; an account-bound item whose only use is its merchant price; an unlock you already have, or a finished collection's item, worth more to a merchant. |
| Extract Upgrades | Gear whose runes, sigils or infusions sell for more than **Extract Upgrades From**. |
| Salvage | Gear that salvaging gives more for than the Trading Post, or that can't be sold there. |
| Sell on Trading Post | Gear, upgrades and other tradeable items that sell for at least **Sell on Trading Post From** after fees, and aren't used in crafting. |
| Refine | At least **Refine From** of a material whose refined form sells for more. |
| Delete | An item with no use left that can't be sold or salvaged: an unlock you already have, a finished collection's item. Never items that can't be got again. |
| Play to Use | An account-bound item used in play: at an event, a vendor or a place. The advice is the item's own description. |
| Keep | Bags, tools, salvage kits, food and utilities, ascended gear, festival items, items for collections (without the progression permission), and anything used in crafting. |

Salvage values are estimates: for rare and exotic gear of level 68 and up, its Glob of Ectoplasm; for other gear, the wiki's salvage materials at their Trading Post price times **Salvage Materials per Item**.

### Display in Inventory

While it's on and your inventory is open, each slot is framed in its advice's colour, and hovering one shows what to do with it next to the cursor (left of it, clear of the game's own tooltip). Clicks and drags go to the game as usual.

It finds the inventory window by the bag picture at its top left (as Quick Item does), so keep that on screen, then reads the slots by their frames: rows, columns, bag headings and empty slots. It works with bags shown or hidden, at any window width, and while scrolled. Your bags, in their order from the API, are laid out as the game lays them out, at the scroll the rows on screen show, and each slot is then checked against its item's icon. A slot that doesn't match (you moved something since the API's last update) is recognised by its icon among your items, and its advice line says so; your bags are read again soon after.

Markers hide while the inventory scrolls or is dragged, and come back once it's still. It looks at the game only while you're in game with the game focused and the map closed.

## Settings

Press **Settings** in the Inventory Cleanup window or on the module's page in Blish HUD's settings, or set a corner icon click to **Open Settings**. The settings are in tabs down the window's left side: General, Advice, Kept Items and Advanced, then **Information and Help** and **Updates**. Each slider has a box to type its value in, and a **Default** button.

### General

Inventory Cleanup Window:

- **Open Window Hotkey** (unset) – opens or closes the window. Its button **Open Inventory Cleanup** opens it too.

Display in Inventory:

- **Display in Inventory** (off) – colour the game's inventory slots by their advice while it's open.
- **Toggle Display in Inventory Hotkey** (unset) – turns Display in Inventory on or off.
- **Marker Style** (Border) – Border: a frame in the advice's colour. Corner: a square in the slot's bottom left corner. Tint: the whole slot shaded.
- **Show Advice by the Cursor** (on) – while the cursor is over a marked slot, show the advice and why.
- **Hide Markers for Keep** (on) – mark only items to do something with. Off: items to keep get a faint white frame.

Corner Icon:

- **Register Corner Icon** (on) – show the icon at the top left.
- **Corner Icon Left Click Action** (Open Inventory Cleanup) – Open Inventory Cleanup, Toggle Display in Inventory, Open Settings or Nothing.
- **Corner Icon Right Click Action** (Toggle Display in Inventory) – the same choices.

### Advice

Prices:

- **Trading Post Price** (Sell Listing) – Sell Listing: what listing an item gives once it sells (the lowest sell listing). Instant Sell: what selling to the highest buy order gives now. Both after the Trading Post's 15 % fees.
- **Sell on Trading Post From (Silver)** (5) – the least an item must bring, after fees, to advise the Trading Post.
- **Extract Upgrades From (Silver)** (50) – the least a piece of gear's upgrades must bring together, after fees, to advise taking them out first.

Salvaging, Refining and Storage:

- **Salvage Materials per Item** (2) – how many materials salvaging fine or masterwork gear gives on average, for the salvage estimate.
- **Refine From** (250) – advise refining a material once you have this many, if its refined form sells for more.
- **Material Storage Size** (Auto) – how many of each material your material storage holds. Auto works it out from the most you have of any material, as the API doesn't say.

Data:

- **Use the Wiki's Data** (on) – also ask the official wiki about your items. Off: advice from the GW2 API alone.

### Kept Items

The items whose advice you chose, each with **Reset Advice**.

### Advanced

- **Save Inventory Screenshots** (off) – while Display in Inventory is on, save a picture of the inventory every few seconds, with the slots it found framed (green: marked, grey: not marked, red: empty, yellow: covered by a menu or tooltip), in the module's `screenshots` folder, each with a copy as captured (the last 10 of each). **Open Screenshots Folder** opens it.

## Troubleshooting

- **"Add an API key…"** – the key needs the account, characters and inventories permissions, and Inventory Cleanup must be allowed to use it (Blish HUD's settings, API Keys, then the module's permissions).
- **Advice on unlock or collection items is missing** – allow the unlocks and progression permissions. The window's status line says which are missing.
- **"The wiki couldn't be reached"** – advice is made from the API alone until the wiki answers again. Some security software blocks Blish HUD's downloads; Blish HUD tells you if so.
- **An item I just picked up has no advice** – the GW2 API updates bags every few minutes. Press Refresh a bit later.
- **Display in Inventory shows nothing** – keep the bag picture at the inventory's top left on screen, and give the inventory a moment after opening or scrolling. If slots are marked wrongly, turn on **Save Inventory Screenshots**, open the inventory, and send a picture from the screenshots folder with your report.
- **Markers are a frame off while I drag the inventory** – they hide while it moves and come back once it's still.

Data the module downloads (item details, game data, the wiki's) is kept in `Documents/Guild Wars 2/addons/blishhud/inventorycleanup` and fetched again after a game update or once it's a week old. Your chosen advice is in `overrides.json` there.
