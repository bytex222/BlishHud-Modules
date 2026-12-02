# Inventory Cleanup

See what to do with every item in your bags, shared slots, bank and material storage, and why: deposit, stack, use to unlock, open, sell to a merchant or on the Trading Post, take the upgrades out, salvage, refine, delete or keep. In its own window, a copy of your storage with a step-by-step walkthrough, or as colours on the game's own inventory. Its Search finds any item anywhere on your account: bags, equipped gear, bank, material storage, Legendary Armory and the Trading Post.

The advice is worked out from data, not from item lists typed in by hand, so it keeps up with new items:

- **The GW2 API:** item types, rarities, flags (account bound, can't be salvaged, can't be sold, bulk use) and merchant prices; Trading Post prices; what material storage holds; which recipes refine an item; which items unlock miniatures, novelties, gliders, mail carriers, finishers and outfits; which collections want which items; the Legendary Armory's limits.
- **Your API key:** every slot of every character's bags, your shared slots, bank and material storage, and what each character has equipped; with the unlocks permission, which recipes, dyes, skins and other unlocks you already have, and what's in your Legendary Armory; with the progression permission, which collections you've finished; with the tradingpost permission, your Trading Post delivery box and orders, for the Search.
- **The official wiki** (its Semantic MediaWiki data): what salvaging gives, festival items, items that can't be got again, Mystic Forge and Homestead recipes that use an item, and what's in containers. Optional (**Use the Wiki's Data**).

Its rules follow zwei2stein's [gw2stacks](https://github.com/zwei2stein/gw2stacks) and MetaForge's Inventory Cleanup.

*Inventory Cleanup is a fan project, not made or endorsed by ArenaNet or NCSOFT.*

## How to Use

1. Add an API key with the **account**, **characters** and **inventories** permissions in Blish HUD's settings (API Keys), and allow Inventory Cleanup to use it. Allow **unlocks** and **progression** too, for advice on unlock items and collection items.
2. Left-click the Inventory Cleanup icon at the top left (or press **Open Window Hotkey**) to open the window.
3. **Walkthrough** lists everything to do, a step for each kind of advice, in order: deposit, stack, use to unlock, add to collections, open or use, sell to a merchant, take upgrades out, salvage, sell on the Trading Post, refine, delete, and items used in play. Each step says how, lists the items by where they are and what they're worth (selling or salvaging them), and has a **Done** box; **Undo Done** brings the steps back. Click an item to see it in its place. Choose **Everywhere**, the bank, material storage, shared slots or one character in the **Show** dropdown at the top to see only its steps (each keeps its own Done boxes). Click a coloured chip off to leave its step out.
4. Pick **Bank**, **Material Storage**, **Shared Slots** or a character on the left (in that order, under **Search** and **Walkthrough**) to see it laid out as in the game. For a character, the **View** dropdown shows each bag under its heading (**Show Bags**), every slot in one run as the game shows them with bags hidden (**No Bags**), or only the slots with an item, no empty ones (**Collapsed**, the default). Under the bags are what the character wears now, by armor, weapons, trinkets, gathering tools and Jade Bot, and its equipped bags; hover one to see which slot it's in. Hover an item for its advice, why (a bound item's reason starts with how it's bound), its prices, whether it's account bound or soulbound, and for gear what salvaging it gives on average, each material's share and its value. Click the coloured chips at the top to show only some advice (click again to show all), or type in the search box to dim what doesn't match, the same way the Search matches (**Clear** empties it).
5. Right-click an item for **Always Keep**, **Set Advice** (choose it yourself), **Reset Advice**, **Copy Chat Link**, **Open Wiki** and the websites from `external-links.json` (see [Search](#search)). Your choice is used for the item wherever you have it, and listed in the settings' **Kept Items** tab. The status line says when something was copied.
6. **Search** (at the top of the list on the left, or **Search Hotkey**) finds items anywhere on your account. See [Search](#search) below.
7. Right-click the icon (or press **Toggle Display in Inventory Hotkey**) to turn on **Display in Inventory**, then open your inventory in game with your Inventory key (set **Inventory Key** if it isn't I). It works in the Account Vault and at crafting stations too, after your Interact key (**Interact Key**, F).

The GW2 API updates your bags every few minutes, so very recent changes may not show yet. Press **Refresh** to read them again.

### The advice

Each advice has its own colour and letter, shown on every item in the window (by default a border and, in the bottom left corner, a box with the letter; see **Marker Style**).

| Advice | When |
|---|---|
| Deposit | A crafting material outside material storage, with room for it there. |
| Stack | The same item in several part stacks across characters, shared slots and the bank, that would take fewer slots together. Only for items you keep. |
| Use to Unlock | A recipe sheet, dye, skin, miniature, novelty, outfit, glider, mail carrier or finisher you haven't unlocked; bag slots, bank tabs and other expansions; a legendary for your Legendary Armory. |
| Add to Collection | An item a collection you haven't finished still needs. |
| Open or Use | A container, or something you use up in bulk (luck, karma, currencies). |
| Sell to Vendor | Junk; an account-bound item whose only use is its merchant price; an unlock you already have, or a finished collection's item, worth more to a merchant (unless it's a crafting material or used in crafting: then it's deposited or kept). |
| Extract Upgrades | Gear whose runes, sigils or infusions sell for more than **Extract Upgrades From**. |
| Salvage | Gear that salvaging gives more for than the Trading Post, or that can't be sold there, as long as it gives at least **Salvage From**. A bound copy of gear others sell (soulbound once equipped, say) can't go on the Trading Post, and its advice says so, with what unbound ones fetch. |
| Sell on Trading Post | Gear, upgrades and other tradeable items that sell for at least **Sell on Trading Post From** after fees, and aren't used in crafting. |
| Refine | At least **Refine From** of a material whose refined form sells for more: at least 1 silver and 5 % more than its ingredients each craft, all of them priced on the Trading Post. |
| Delete | An item with no use left that can't be sold or salvaged: an unlock you already have, a finished collection's item, or gear that can't be sold whose salvage gives less than **Salvage From**. Never items that can't be got again, crafting materials or anything used in crafting. |
| Play to Use | An account-bound item used in play: at an event, a vendor or a place. The advice is the item's own description. |
| Keep (K) | Bags, tools, salvage kits, food and utilities, ascended gear, festival items, items for collections (without the progression permission), and anything used in crafting. |
| No Advice (N) | Nothing in the data says what to do with it. Not marked for what's simply stored in material storage. |

Salvage values are estimates: for rare and exotic gear of level 68 and up, its Glob of Ectoplasm; for other gear, the materials it salvages into at their Trading Post price times **Salvage Materials per Item**. Those are the materials the item's wiki page lists, or, as most gear pages don't list any, those whose own wiki pages say they're salvaged from gear of its kind and level (cloth from light armor, leather from medium armor and back items, ore from heavy armor, logs or ore from weapons by type). Gear is salvaged unless a merchant pays more than that, or it's under **Salvage From**, when it's sold instead (or deleted if it can't be sold).

### Search

**Search** at the top of the window's list finds any item on your account, wherever it is: every character's bags and equipped gear (in every equipment template, with gathering tools, and with the runes, sigils and infusions in it, each found on its own), the bags they carry, the shared slots, bank, material storage (what's stored), the Legendary Armory, and the Trading Post's delivery box, sell orders and buy orders. Type in the search box at the top; results change as you type, and **Clear** empties the box. Your saved searches are in the **Saved Searches** dropdown at the top of the Search, after **Unsaved Search**, the one you're typing; beside it is the shown search's icon (a heart on the magnifier, or the icon you chose).

- Every word must be in the name, in any order, ignoring capitals and accents. Put "words in quotes" to find them together. Type an item's id (or #id), or paste its chat code, to find exactly that item. With **Search Descriptions** on, descriptions count too.
- The dropdowns filter by **type**, **subtype** (within the type), **rarity**, **place** (a character, the bank, the Trading Post…) and **binding** (account bound, soulbound, not bound). A filter works on its own with the box empty, to list every item of that kind. **Clear Filters** resets them. The coloured advice chips filter too; **Currently Equipped** marks what your characters wear and carry equipped (and the upgrades in it), which is found but never advised on.
- **Group by Place** shows each place's items under its name, **Group by Place, Merged** each item once per place with its stacks added up, and **Merge Everything** each item once. **Sort by** Place Order (as the game shows them), Name, Count, Rarity or Value (Trading Post sell listing before fees, else merchant price, times the count). The line above the results says how many there are and what they're worth together. Big counts are shortened (12.3K); hover for the whole number and every place it's in.
- Click an item to see it in its place's view; right-click it for **Show in Place**, **Copy Name**, the usual advice entries, **Copy Chat Link**, **Open Wiki** and websites from `external-links.json` (gw2efficiency, GW2BLTC and GW2TP to start with; edit the file to add your own, with `@@name@@`, `@@chat@@` and `@@id@@` for the item's name, chat code and id).
- **Save Search** keeps the search, its filters, grouping and order in the **Saved Searches** dropdown at the top, to choose again later; right-click a result and choose **Set as Search Icon** to show it with that item's icon. Choose a saved search and press **Remove Saved Search** to take it out. Changing a saved search (its text or a filter) doesn't change the saved one: it becomes the **Unsaved Search**, and **Update Saved Search** saves it over the one it came from.
- In a character's, the bank's or material storage's view, the search box dims what doesn't match; press Enter to search everywhere for it.

When Blish HUD starts, the window shows the list saved last time (without advice) until the API has answered, so the Search works at once.

### Display in Inventory

While it's on and your inventory, the Account Vault (at a banker) or a crafting station is open, each slot is framed in its advice's colour, and hovering one shows what to do with it, why, and what the Trading Post, a merchant or salvaging gives, next to the cursor where Wiki Search's hint goes (below and right of it), and below the hint of Wiki Search, Copy Item Name or Item Destruction while one is shown. Clicks and drags go to the game as usual.

It finds the inventory window by the bag picture at its top left (as Quick Item does), so keep that on screen, then reads the slots by their frames: rows, columns, bag headings and empty slots. It works with bags shown or hidden, at any window width, and while scrolled. Your bags, in their order from the API, are laid out as the game lays them out, at the scroll the rows on screen show, and each slot is then checked against its item's icon. A slot that doesn't match (you moved something since the API's last update) is recognised by its icon among your items, and its advice line says so; your bags are read again soon after.

The Account Vault and the crafting stations (every station has the same hammer and anvil picture) are found the same way, by the picture at their top left. Both have two grids: your bags on the left, and on the right the bank, tab by tab, or the material storage, category by category, whichever tab you've chosen. Each grid is read and followed on its own, so scrolling one hides only its markers. Materials you have none of (drawn faintly by the game) are never marked. On a station's crafting tabs there are no slots, so nothing is marked until you choose its bank or material storage tab. The inventory can be open beside the vault or a station: both are marked.

It doesn't watch the screen all the time: it looks for the inventory for two seconds after Display in Inventory is turned on and after you press **Inventory Key**, and for the Account Vault and crafting stations after you press **Interact Key** (with Display in Inventory on or off), and follows each window while it's open. Pressing the Inventory key while the inventory is shown closes it, so its markers go at once. Once a window is closed, nothing is looked at until you press its key again. The game also opens the inventory at merchants; for that, or a bank opened by clicking, press **Toggle Display in Inventory Hotkey**, which looks for every window again while Display in Inventory is on but not showing.

While the inventory is shown, a small bag sits just left of the game's Deposit All Materials button: click it to turn Display in Inventory on or off (it's greyed out while off). While Display in Inventory is on, a **Refresh** button (two arrows in a circle) sits left of the bag. It reads this character's bags from the API again, for after you've moved things; the API can still be a few minutes behind. Both stay while the inventory and its Deposit All Materials button are found, scrolling included. In the Account Vault and at crafting stations they sit in the title bar, just left of the close button (found by the cog at the end of the right-hand search box), and Refresh reads the bank and material storage again with your bags. While several windows are open, the buttons are in the one opened last.

Markers hide while a grid scrolls or its window is dragged, and come back once it's still. Making the window bigger or smaller reads it again, even with the cursor left on its corner. It keeps looking with the map open (the inventory opens over it) and while you type in chat. While neither the game nor Blish HUD has focus it stops looking and leaves the markers where they are, as the inventory can't move then. It slows down while nothing in the inventory changes.

## Settings

Press **Settings** in the Inventory Cleanup window or on the module's page in Blish HUD's settings, or set a corner icon click to **Open Settings**. The settings are in tabs down the window's left side: General, Advice, Kept Items and Advanced, then **Information and Help** and **Updates**. Each slider has a box to type its value in, and a **Default** button.

### General

Inventory Cleanup Window:

- **Open Window Hotkey** (unset) – opens or closes the window. Its button **Open Inventory Cleanup** opens it too.
- **Marker Style** (Border and Mark) – how the window marks each item's advice: Border and Mark, Border, Dot or Tint, as for Display in Inventory below.
- **Focus the Search Box When Opened** (off) – put the cursor in the search box whenever the window opens.
- **Refresh While Open (Minutes)** (10) – while the window is open, read your items again after this many minutes (3 to 33).

Search:

- **Search Hotkey** (unset) – opens the window's Search with the cursor in the search box; pressed while the Search is shown, closes the window. Its button **Open Search** opens it too.
- **Group By** (By Place) – how a new search groups what it finds: By Place, By Place, Merged, or Merged. Each search can change it.
- **Search Descriptions** (off) – also find items whose description has the words.
- **Search Equipped Gear** (on) – find what your characters wear, in every equipment template, and their gathering tools, with the upgrades and infusions in them.
- **Search Equipped Bags** (on) – find the bags your characters carry.
- **Search Legendary Armory** (on) – find the gear in your Legendary Armory (needs the unlocks permission).
- **Search Trading Post** (on) – find what's in the delivery box, and your sell and buy orders (needs the tradingpost permission).

Display in Inventory:

- **Display in Inventory** (off) – colour the slots of the game's inventory, Account Vault and crafting stations (your bags, bank and material storage) by their advice while they're open.
- **Show On and Off Button in the Inventory** (on) – a bag left of the inventory's Deposit All Materials button (and the Account Vault's and crafting stations' close button), as big as it, that turns Display in Inventory on and off. Off: use **Toggle Display in Inventory Hotkey** or the corner icon.
- **Toggle Display in Inventory Hotkey** (unset) – turns Display in Inventory on, or off while it's showing. Pressed while it's on but not showing (the inventory opened at a merchant, or the bank opened by a click), it looks for the inventory, the Account Vault and crafting stations again.
- **Inventory Key** (I) – your game's Inventory key. The inventory is looked for for a moment after you press it, and not otherwise, for Display in Inventory and its on and off button (so it's used with Display in Inventory off too, unless the button is hidden as well). The key still reaches the game.
- **Wait After Closing the Inventory (ms)** (500) – when **Inventory Key** is pressed while the inventory's markers or buttons are shown, wait this long before looking for the inventory again, so it isn't found while it fades out (0 to 2000). If the key didn't close it (typed into chat), it's found again after the wait.
- **Interact Key** (F) – your game's Interact key. The Account Vault and crafting stations are looked for for a moment after you press it, and not otherwise, as **Inventory Key** does for the inventory. The key still reaches the game.
- **Marker Style** (Border and Mark) – how the game's inventory slots are marked. Border and Mark: a frame in the advice's colour and its letter in the bottom left corner. Border: the frame alone. Dot: a circle in the slot's top left corner. Tint: the whole slot shaded.
- **Show Advice by the Cursor** (on) – while the cursor is over a marked slot, show the advice, why, and its prices.
- **Hide Markers for Keep and No Advice** (on) – mark only items to do something with. Off: items to keep and items with no advice are marked too, each in its own colour.
- **Tell Me When the Inventory Isn't Found** (off) – after a look for the inventory, the Account Vault or a crafting station finds nothing, say so. For checking **Inventory Key** and **Interact Key**.

Corner Icon:

- **Register Corner Icon** (on) – show the icon at the top left.
- **Corner Icon Left Click Action** (Open Inventory Cleanup) – Open Inventory Cleanup, Open Search, Toggle Display in Inventory, Open Settings or Nothing.
- **Corner Icon Right Click Action** (Toggle Display in Inventory) – the same choices.

### Advice

Prices:

- **Trading Post Price** (Sell Listing) – Sell Listing: what listing an item gives once it sells (the lowest sell listing). Instant Sell: what selling to the highest buy order gives now; an item nobody is buying isn't advised for the Trading Post, and its notes say what a listing would give. Both after the Trading Post's 15 % fees.
- **Sell on Trading Post From (Silver)** (5) – the least an item must bring, after fees, to advise the Trading Post.
- **Extract Upgrades From (Silver)** (50) – the least a piece of gear's upgrades must bring together, after fees, to advise taking them out first.

Salvaging, Refining and Storage:

- **Salvage From (Silver)** (0) – the least salvaging a piece of gear must give, by the salvage estimate, to advise salvaging it; cheaper gear is sold, or deleted if it can't be sold.
- **Salvage Materials per Item** (2) – how many materials salvaging fine or masterwork gear gives on average, for the salvage estimate.
- **Refine From** (250) – advise refining a material once you have this many, if its refined form sells for more.
- **Material Storage Size** (Auto) – how many of each material your material storage holds: Auto, or 250 to 3000 in steps of 250. Auto works it out from the most you have of any material, as the API doesn't say.

Data:

- **Use the Wiki's Data** (on) – also ask the official wiki about your items. Off: advice from the GW2 API alone.

### Kept Items

The items whose advice you chose, each with its advice to change and **Reset Advice**.

### Advanced

- **Save Inventory Screenshots** (off) – while Display in Inventory is on, save a picture of the inventory (or the vault or station) every few seconds, with the slots it found framed (green: marked, grey: not marked, red: empty, yellow: covered by a menu or tooltip), in the module's `screenshots` folder, each with a copy as captured (the last 10 of each). **Open Screenshots Folder** opens it.

## Troubleshooting

- **"Add an API key…"** – the key needs the account, characters and inventories permissions, and Inventory Cleanup must be allowed to use it (Blish HUD's settings, API Keys, then the module's permissions).
- **Advice on unlock or collection items is missing** – allow the unlocks and progression permissions. The window's status line says which are missing.
- **"The wiki couldn't be reached"** – advice is made from the API alone until the wiki answers again. Some security software blocks Blish HUD's downloads; Blish HUD tells you if so.
- **An item I just picked up has no advice** – the GW2 API updates bags every few minutes. Press Refresh a bit later.
- **"Couldn't read … bags"** – the API didn't answer for that character this time; its bags are left out until Refresh reads them.
- **Display in Inventory shows nothing** – check **Inventory Key** matches your game's key (turn on **Tell Me When the Inventory Isn't Found** to see when a look finds nothing), or press **Toggle Display in Inventory Hotkey** with the inventory open. For the Account Vault and crafting stations, check **Interact Key**. Keep the picture at the window's top left on screen, and give the inventory a moment after opening or scrolling. If slots are marked wrongly, turn on **Save Inventory Screenshots**, open the inventory, and send a picture from the screenshots folder with your report.
- **The Search doesn't find my Trading Post orders** – allow the tradingpost permission. Equipment templates other than the one in use need the builds permission.
- **Markers are a frame off while I drag the inventory** – they hide while it moves and come back once it's still.

Data the module downloads (item details, game data, the wiki's) is kept in `Documents/Guild Wars 2/addons/blishhud/inventorycleanup` and fetched again after a game update or once it's a week old. Your chosen advice is in `overrides.json` there, your saved searches in `saved-searches.json`, the Search's websites in `external-links.json`, and the list of your items from last time, with their advice, in `cache-account.json`.
