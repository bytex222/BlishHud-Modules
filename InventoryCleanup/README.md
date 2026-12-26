# Inventory Cleanup

See what to do with every item in your bags, shared slots, bank and material storage, and why: deposit, stack, use to unlock, open, use, exchange at a vendor, feed to a gobbler, sell to a vendor or on the Trading Post, take the upgrades out, salvage, refine, delete or keep. In its own window, a copy of your storage with a step-by-step walkthrough, or as colours on the game's own inventory. Its Search finds any item anywhere on your account: bags, equipped gear, bank, material storage, Legendary Armory and the Trading Post.

The advice is worked out from data, so it keeps up with new items:

- **The GW2 API:** item types, rarities, flags (account bound, can't be salvaged, can't be sold, bulk use) and vendor prices; Trading Post prices; what material storage holds; which recipes refine an item; which items unlock miniatures, novelties, gliders, mail carriers, finishers and outfits; which collections want which items; the Legendary Armory's limits.
- **Your API key:** every slot of every character's bags, your shared slots, bank and material storage, and what each character has equipped; with the unlocks permission, which recipes, dyes, skins and other unlocks you already have, and what's in your Legendary Armory; with the progression permission, which collections you've finished and your luck; with the tradingpost permission, your Trading Post delivery box and orders, for the Search and the window's **Trading Post**.
- **The official wiki** (its Semantic MediaWiki data): what salvaging gives (and with which kinds of kit), festival items, items that can't be got again, Mystic Forge and Homestead recipes that use an item, and what's in containers, which vendors take an item in exchange and what they give for it, and Gem Store items. Optional (**Use the Wiki's Data**).
- **The built-in advice list** (`advice-list.json`): what no API says, so far the gobblers and a few single items. See [The built-in advice list](#the-built-in-advice-list).

Its rules follow zwei2stein's [gw2stacks](https://github.com/zwei2stein/gw2stacks) and MetaForge's Inventory Cleanup.

*Inventory Cleanup is a fan project, not made or endorsed by ArenaNet or NCSOFT.*

## How to Use

1. Add an API key with the **account**, **characters** and **inventories** permissions in Blish HUD's settings (API Keys), and allow Inventory Cleanup to use it. Allow **unlocks** and **progression** too, for advice on unlock items and collection items.
2. Left-click the Inventory Cleanup icon at the top left (or press **Open Window Hotkey**) to open the window.
3. **Walkthrough** lists everything to do, a step for each kind of advice, in order: deposit, stack, use to unlock, add to collections, open, use, convert at a vendor, feed to a gobbler, sell to a vendor, take upgrades out, salvage, sell on the Trading Post, refine, delete, and items used in play. Each step says how, lists the items by where they are and what they're worth (selling or salvaging them), and has a **Done** box; **Undo Done** brings the steps back. Click an item to see it in its place. Choose **Everywhere**, the bank, material storage, shared slots or one character in the **Show** dropdown at the top to see only its steps (each keeps its own Done boxes). Click a coloured chip off to leave its step out.
4. Pick **Bank**, **Material Storage**, **Shared Slots** or a character on the left (in that order, under **Search**, **Walkthrough** and **Trading Post**) to see it laid out as in the game. For a character, the **View** dropdown shows each bag under its heading (**Show Bags**), every slot in one run as the game shows them with bags hidden (**No Bags**), or only the slots with an item, no empty ones (**Collapsed**, the default). The bank has its own **View** dropdown: each tab under its heading (**Show Tabs**, the default), every slot in one run (**No Tabs**), or only the slots with an item (**Collapsed**). Under the bags are what the character wears now, by armor, weapons, trinkets, gathering tools and Jade Bot, and its equipped bags; hover one to see which slot it's in. Hover an item for its advice, why (a bound item's reason starts with how it's bound), any other advice that also fits (**Or:**, each with its reason: Extract Upgrades, Or: Salvage, say; Delete is advised only when nothing else fits), its prices (the Trading Post's lowest sell listing and highest buy order before fees, what it brings after the 15 % fees, the vendor's price), whether it's account bound or soulbound, and for gear what salvaging it gives on average, each material's share and its value. Click the coloured chips at the top to show only some advice (click again to show all), or type in the search box to dim what doesn't match, the same way the Search matches (**Clear** empties it).
5. Pick **Trading Post**, on the left under **Walkthrough**, to see the **Items Waiting** in the delivery box to be picked up, your **Buy Orders** and **Sell Orders**, each under its heading with how many there are and what they're worth (the delivery box's coins too). Hover an order for its price each and in all. They're never advised on. It needs the tradingpost permission.
6. Right-click an item for **Always Keep**, **Set Advice** (choose it yourself), **Reset Advice**, **Copy Chat Link**, **Open Wiki**, **See Collection** (for an item a collection wants: opens the collection's wiki page, or choose one if several want it) and the websites from `external-links.json` (see [Search](#search)). Your choice is used for the item wherever you have it, and listed in the settings' **Kept Items** tab. The status line says when something was copied.
7. **Search** (at the top of the list on the left, or **Search Hotkey**) finds items anywhere on your account. See [Search](#search) below.
8. Open your inventory in game with your Inventory key (set **Inventory Key** if it isn't I) and click the small bag left of its Deposit All Materials button to turn on its markers (**Display in Inventory**). The Account Vault, crafting stations and a vendor's Sell tab have their own bag and their own markers, after your Interact key (**Interact Key**, F), and so does the Hero window's Equipment tab, after your Hero key (**Hero Key**, H). Right-clicking the icon (or **Toggle Display in Inventory Hotkey**) turns the markers of every window that's open on or off together.

The GW2 API updates your bags every few minutes, so very recent changes may not show yet. Press **Refresh** to read them again.

At character select, before you've entered the game, Blish HUD can't tell which API key to use, so your items can't be read. **Refresh** then updates only the advice and prices of the items saved last time, and the window warns that they may be out of date. Your items are read again once you're in game with the window open or an overlay on.

### The advice

Each advice has its own colour and letter, shown on every item in the window (by default a border and, in the bottom left corner, a box with the letter; see **Marker Style**).

| Advice | When |
|---|---|
| Deposit | A crafting material outside material storage, with room for it there. |
| Stack | The same item in several part stacks across characters, shared slots and the bank, that would take fewer slots together. Only for items you keep. |
| Use to Unlock | A recipe sheet, dye, skin item, miniature, novelty, outfit, glider, mail carrier or finisher you haven't unlocked; bag slots, bank tabs and other expansions; a legendary for your Legendary Armory. |
| Add to Collection | An item a collection you haven't finished still needs. |
| Open | A container, unless it sells unopened for more than everything the wiki says it always gives, or for at least 1 gold when not everything in it can be priced and what can fetches less (then selling is advised, with Open listed under it). A chest that needs a key (a Black Lion Chest) is kept instead. Also an item that opens a vendor of its own to choose from (a skin selection, a claim ticket, a Skirmish Chest). |
| Use | Something you use up in bulk, turning it into what it gives (luck, karma, currencies, unlocks), unless it can be sold on the Trading Post or is used in crafting (then that's advised, with Use listed under it). Boosters (experience, karma, magic find and the like) are always advised to use, with a worthwhile Trading Post sale listed under it. Essences of Luck say how much luck is left before the cap. Also a skin item whose skin you've already unlocked and that can't be sold: it puts the look on gear without a transmutation charge, with Delete listed under it. And a consumable the data says nothing else about. |
| Convert at a Vendor (Cv) | An item a vendor takes in exchange for something else (by the wiki), when it isn't worth more on the Trading Post. It says what each vendor gives for it and what else that costs ("Ely Scorchfire gives Thermal Emplacement for 1, with 50 Lump of Mistonium…"), or a few of a vendor's offers when it has many. For an account-bound one, the item's own description (often where the vendor is) follows. |
| Feed to Gobbler (G) | An item a gobbler you have takes (a Candy Corn Gobbler, Mawdrey II, Princess, Gleam of Sentience…; see [The built-in advice list](#the-built-in-advice-list)), when you have enough for a trade, and material storage has no room for it. It names the gobbler, what a trade takes and gives, and how many trades a day. A gobbler you don't have that would take it is listed under the main advice instead. |
| Sell to Vendor | Junk (unless the wiki says it's used somewhere, as a few event items labelled junk are); an account-bound item whose only use is its vendor price; an unlock you already have, or an item no collection needs any more (finished, or it's already been added), worth more to a vendor (unless it's a crafting material or used in crafting: then it's deposited or kept); an item nothing uses that a vendor pays at least as much for as the Trading Post. |
| Extract Upgrades | Gear whose runes, sigils or infusions sell for more than **Extract Upgrades From**. |
| Salvage | Gear, and salvage items (scraps, chunks, garments), that salvaging gives more for than the Trading Post, or that can't be sold there, as long as it gives at least **Salvage From**. The advice names the kit: a Basic Salvage Kit or Copper-Fed Salvage-o-Matic, or for rare and exotic gear of level 68 and up, a Master's or Mystic Salvage Kit or Silver-Fed Salvage-o-Matic. A bound copy of gear others sell (soulbound once equipped, say) can't go on the Trading Post, and its advice says so, with what unbound ones fetch. Rare and exotic gear the wiki says is used to make something (an upgraded version, a precursor) is kept instead. |
| Sell on Trading Post | Gear, upgrades and other tradeable items that sell for at least **Sell on Trading Post From** after fees, and aren't used in crafting. Cheaper ones too when nothing else (a vendor, salvaging, crafting) brings anything for them; for a consumable, such as a tonic, using it is listed under that. |
| Refine | At least **Refine From** of a material whose refined form sells for more: at least 1 silver and 5 % more than its ingredients each craft, all of them priced on the Trading Post. Or, for what can't be sold (account-bound Bloodstone Dust, say) and that material storage is full of, a refinement taking several of it, with every ingredient on hand, to save space. |
| Delete | An item with no use left that can't be sold or salvaged: an unlock you already have (for a skin item, Use is advised, with Delete under it), a finished collection's item, gear that can't be sold whose salvage gives less than **Salvage From**, a spare bag that can't be sold, or Essences of Luck once your luck is at its cap (300 % magic find; needs the progression permission). Never items that can't be got again, crafting materials, anything used in crafting, Gem Store or Black Lion items, or items the game warns about before destroying (those are kept). |
| Play to Use | An account-bound item used in play: at an event, a vendor or a place, or for a buff. The advice is the item's own description. It's never listed under other advice, which already says it. |
| Keep (K) | Bags, tools, salvage kits, gobblers, gizmos that never run out and keys, food and utilities, ascended gear, festival items, chests that need a key, items for collections (without the progression permission), a finished collection's gizmo that may still be useful in play, and anything used in crafting (with its Trading Post sale listed under it). What's stored in material storage, with a sale worth making listed under it; it isn't marked there. Anything the data says nothing about is kept too: **Open Wiki** in its menu says more. A bag is only kept while a character could use it: if every character carries bags at least as big (of the same kind, invisible or not) and none has an empty bag slot, it's sold instead. |
| No Advice (N) | Only for an item whose details the API hasn't given: everything else has advice. |

The main advice decides an item's colour, its walkthrough step and its chip. Hovering also lists up to two other pieces of advice that fit (**Or:**), such as selling a collection item instead, equipping gear whose skin isn't in your wardrobe yet, salvaging ascended gear with an Ascended Salvage Tool (attuning a ring first, as an attuned ring gives more Stabilizing Matrices; not back items, which aren't worth it), or salvaging crafted gear with a Research Kit for Research Notes.

Salvage values are estimates, less the cost of one use of the kit: for rare and exotic gear of level 68 and up, its Glob of Ectoplasm (exotics also give Globs of Dark Matter, which are account bound, so listed but not counted); for other gear and salvage items, the materials they salvage into at their Trading Post price times **Salvage Materials per Item**. Those are the materials the item's wiki page lists, or, as most gear pages don't list any, those whose own wiki pages say they're salvaged from gear of its kind and level (cloth from light armor, leather from medium armor and back items, ore from heavy armor, logs or ore from weapons by type). Gear is salvaged unless a vendor pays more than that, or it's under **Salvage From**, when it's sold instead (or deleted if it can't be sold).

A container is weighed by what the wiki says it always gives, at Trading Post prices: if that's everything in it and it fetches less than the container sells for unopened, selling is advised; if not everything in it can be priced, selling is advised when it sells unopened for at least 1 gold and for more than what can be priced; otherwise its advice says what's certain in it next to its price.

### The built-in advice list

Some advice no API gives: which gobblers (gizmos that trade materials for goodie bags or boosts) take which items, how many a trade takes and how many trades a day. The module carries its own list of these, taken from the wiki's [Portable exchanger](https://wiki.guildwars2.com/wiki/Portable_exchanger) page, and writes it to `advice-list.json` in its folder (see [Troubleshooting](#troubleshooting)) the first time it runs. After that it reads the file as it is, so you can add or fix entries yourself if the game has changed and the module hasn't caught up; it reads the file again when you change it (Refresh, or the next re-advice).

Each entry gives an item (`item`, its name, and `id`, its game id; without an id the name is matched) its `advice` (any advice's name, such as `Convert` or `Delete`, with a `reason` sentence; or `Gobbler`, with a `gobbler` block: its `name` and `id`, `takes` (how many a trade takes), `with` (anything else each trade takes), `dailyTrades` (empty: no limit) and `gives`). An entry that isn't a gobbler decides the item's advice outright. Entries marked `"builtIn": true` are the module's: when an update brings a newer list, those are replaced and the rest are kept, so take that line out of an entry you've changed to keep your change. A file that can't be read is left alone (the module's own list is used until you fix or delete it), and entries it can't use are named in Blish HUD's log.

Your own choices (**Always Keep**, **Set Advice**) aren't in this file: they're in `overrides.json`, and always win.

### Search

**Search** at the top of the window's list finds any item on your account, wherever it is: every character's bags and equipped gear (in every equipment template, with gathering tools, and with the runes, sigils and infusions in it, each found on its own), the bags they carry, the shared slots, bank, material storage (what's stored), the Legendary Armory, and the Trading Post's delivery box, sell orders and buy orders. Type in the search box at the top; results change as you type, and **Clear** empties the box. Your saved searches are in the **Saved Searches** dropdown at the top of the Search, after **Unsaved Search**, the one you're typing; beside it is the shown search's icon (a heart on the magnifier, or the icon you chose).

- Every word must be in the name, in any order, ignoring capitals and accents. Put "words in quotes" to find them together. Type an item's id (or #id), or paste its chat code, to find exactly that item. With **Search Descriptions** on, descriptions count too.
- The dropdowns filter by **type**, **subtype** (within the type), **rarity**, **place** (a character, the bank, the Trading Post…) and **binding** (account bound, soulbound, not bound). A filter works on its own with the box empty, to list every item of that kind. **Clear Filters** resets them. The coloured advice chips filter too; **Currently Equipped** marks what your characters wear and carry equipped (and the upgrades in it), which is found but never advised on.
- **Group by Place** shows each place's items under its name, **Group by Place, Merged** each item once per place with its stacks added up, and **Merge Everything** each item once. **Sort by** Place Order (as the game shows them), Name, Count, Rarity or Value (Trading Post sell listing before fees, else vendor price, times the count). The line above the results says how many there are and what they're worth together. Big counts are shortened (12.3K); hover for the whole number and every place it's in.
- Click an item to see it in its place's view; right-click it for **Show in Place**, **Copy Name**, the usual advice entries, **Copy Chat Link**, **Open Wiki** and websites from `external-links.json` (gw2efficiency's crafting calculator, GW2BLTC and GW2TP to start with; edit the file to add your own, with `@@name@@`, `@@chat@@` and `@@id@@` for the item's name, chat code and id).
- **Save Search** keeps the search, its filters, grouping and order in the **Saved Searches** dropdown at the top, to choose again later; right-click a result and choose **Set as Search Icon** to show it with that item's icon. Choose a saved search and press **Remove Saved Search** to take it out. Changing a saved search (its text or a filter) doesn't change the saved one: it becomes the **Unsaved Search**, and **Update Saved Search** saves it over the one it came from.
- In a character's, the bank's or material storage's view, the search box dims what doesn't match; press Enter to search everywhere for it.

When Blish HUD starts, the window shows the list saved last time (without advice) until the API has answered, so the Search works at once.

### Display in Inventory

Display in Inventory is five overlays, each turned on and off on its own: **Inventory**, **Bank**, **Material Storage**, **Vendor** and **Hero Equipment**. In the Account Vault and at crafting stations, both grids (your bags and the bank or material storage) are the Bank overlay while the Bank tab is chosen, and the Material Storage overlay on its tab. Each overlay has a setting that allows it at all (**Allow Inventory Overlay** and so on, on): off, its window isn't looked for and has no buttons. Its **Current Overlay Status** is whether its markers are on now. Closing a window (its key, Escape, or its close button) hides its markers at once.

While an overlay is on and its window (your inventory, the Account Vault (at a banker), a crafting station, a vendor's Sell tab or the Hero window's Equipment tab) is open, each slot (or each item on the Sell tab) is framed in its advice's colour, and hovering one shows what to do with it, why, and what the Trading Post, a vendor or salvaging gives, next to the cursor where Wiki Search's hint goes (below and right of it), and below the hint of Wiki Search, Copy Item Name or Item Destruction while one is shown; at a vendor it's above the cursor, as the game's own tooltip is below it there. Clicks and drags go to the game as usual.

It finds the inventory window by the bag picture at its top left (as Instant Inventory Items does), so keep that on screen, then reads the slots by their frames: rows, columns, bag headings and empty slots. It works with bags shown or hidden, at any window width, and while scrolled. Your bags, in their order from the API, are laid out as the game lays them out, at the scroll the rows on screen show, and each slot is then checked against its item's icon. A slot that doesn't match (you moved something since the API's last update) is recognised by its icon among your items, and its advice line says so; your bags are read again soon after.

The Account Vault and the crafting stations (every station has the same hammer and anvil picture) are found the same way, by the picture at their top left. Both have two grids: your bags on the left, and on the right the bank, tab by tab, or the material storage, category by category, whichever tab you've chosen. Each grid is read and followed on its own, so scrolling one hides only its markers. Materials you have none of (drawn faintly by the game) are never marked. On a station's crafting tabs there are no slots, so nothing is marked until you choose its bank or material storage tab. The inventory can be open beside the vault or a station: both are marked.

At a vendor, the items on its Sell tab (the coins at the window's left) are marked: each row's icon is framed in its advice's colour, and hovering anywhere on the row shows the advice line. The vendor's window is found by the sack at its top left and that tab, chosen or not, as it opens on the vendor's goods (by the tab alone if there's no sack or it's covered); only while the Sell tab is chosen is anything marked. The rows are read wherever the list is scrolled, and each item is recognised by its icon among your items. Two stacks of the same item get the same advice there, as the list doesn't say which slot each row is.

In the Hero window (your Hero key), the Equipment tab's list of the gear in your bags is marked: the window is found by the sword and shield at its top left on every tab, and its slots are marked only while the Equipment tab is chosen, so clicking that tab marks them at once. The list is read wherever it's scrolled, whatever its filter or search, and each item is recognised by its icon among your bags' and shared slots' items; as at a vendor, two of the same item get the same advice. The list also holds the gear worn in your other equipment templates: it has no advice of its own and is marked **Currently Equipped**, saying which templates it's in.

It doesn't watch the screen all the time: it looks for the inventory for two seconds after an overlay is turned on and after you press **Inventory Key**, for the Account Vault, crafting stations and vendors after you press **Interact Key**, and for the Hero window after you press **Hero Key** (with their overlays on or off, for their bag button), and follows each window while it's open: a vendor's window is followed while you switch between its tabs, so choosing Sell marks its items at once. Pressing the Inventory key while the inventory is shown closes it, so its markers go at once. Once a window is closed, nothing is looked at until you press its key again. The game also opens the inventory at vendors; for that, or a bank or vendor opened by clicking, press **Toggle Display in Inventory Hotkey**, which looks for every window again while an overlay is on but no window is shown.

While the inventory is shown, a small bag sits just left of the game's Deposit All Materials button: click it to turn the Inventory overlay on or off (it's greyed out while off), or right-click it to open the Inventory Cleanup window at this character's bags. Every window has the same bag, and it turns that window's own overlay on and off: in the Account Vault or at a station, Bank or Material Storage by the tab chosen (both before the tab is known), and right-clicking it there opens the window at the bank or material storage. While the window's overlay is on, a **Refresh** button (two arrows in a circle) sits left of the bag. It reads this character's bags from the API again, for after you've moved things; the API can still be a few minutes behind. While a read runs its arrows turn and its tooltip says what's being read; the window's **Refresh** button is greyed out then too. Both stay while the inventory and its Deposit All Materials button are found, scrolling included. In the Account Vault and at crafting stations they sit in the title bar, just left of the close button (found by the cog at the end of the right-hand search box), and Refresh reads the bank and material storage again with your bags. At a vendor and in the Hero window they sit just left of its close button, on every tab, and Refresh reads your bags again (selling and equipping change them). While several windows are open, the buttons are in the one opened last.

Markers hide while a grid scrolls or its window is dragged, and come back once it's still. Making the window bigger or smaller reads it again, even with the cursor left on its corner. It keeps looking with the map open (the inventory opens over it) and while you type in chat. While neither the game nor Blish HUD has focus it stops looking and leaves the markers where they are, as the inventory can't move then. It slows down while nothing in the inventory changes.

## Settings

Press **Settings** in the Inventory Cleanup window or on the module's page in Blish HUD's settings, or set a corner icon click to **Open Settings**. The settings are in tabs down the window's left side: General, Overlays, Advice, Kept Items and Advanced, then **Information and Help** and **Updates**. Each slider has a box to type its value in, and a **Default** button.

### General

Inventory Cleanup Window:

- **Open Window Hotkey** (unset) – opens or closes the window. Its button **Open Inventory Cleanup** opens it too.
- **Marker Style** (Border and Mark) – how the window marks each item's advice: Border and Mark, Border, Dot, Tint or Off, as for the overlays below.
- **Item Icon Size** (42) – how big item icons are in the window, in pixels (30 to 80): in each place, the Search, the Trading Post and the walkthrough.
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
- **Show Advice by the Cursor** (on) – a result's tooltip says what to do with the item and why. Off: the tooltip shows only the item, where it is and its prices.
- **Advice Shown** (a group, shut at first) – a checkbox for each advice (on): off, results with that advice are still found, without a marker.

Tooltips:

- **Tooltip Offset** (25) – how far below and right of the cursor item tooltips (in the window) and the advice by the cursor (in the game's windows) are shown (0 to 100). Near the screen's right or bottom edge they go to the cursor's other side, as far away; while another module's hint is shown, they go below it.

Display in Inventory (every window):

- **Show On and Off Button in Windows** (on) – a bag left of the inventory's Deposit All Materials button (and the Account Vault's, crafting stations', vendors' and the Hero window's close button), as big as it, that turns that window's markers on and off. It isn't shown where the window's overlay isn't allowed (in the Account Vault, on the Bank tab with only Material Storage Overlay on, or the other way round). Off: use the settings above, **Toggle Display in Inventory Hotkey** or the corner icon.
- **Toggle Display in Inventory Hotkey** (unset) – turns the markers of every window that's open on or off together: all on turns them off, all off turns them on, and a mix goes the way most of them are (all off if it's half and half). With none open and every overlay off, turns them all on. Pressed while markers are on but no window is shown (the inventory opened at a vendor, or the bank opened by a click), it looks for the inventory, the Account Vault, crafting stations, vendors and the Hero window again.
- **Inventory Key** (I) – your game's Inventory key. The inventory is looked for for a moment after you press it, and not otherwise, for its markers and its on and off button (so it's used with the Inventory markers off too, unless the button is hidden as well). The key still reaches the game.
- **Wait After Closing a Window (ms)** (160) – when a window with markers or buttons shown is closed (**Inventory Key** for the inventory, **Hero Key** for the Hero window, Escape for any, or a click on the window's close button), they go at once, and the window is looked for again after this long, so it isn't found while it fades out (0 to 2000). Escape while typing in chat is left alone. If it didn't close (the key typed into chat), it's found again after the wait.
- **Interact Key** (F) – your game's Interact key. The Account Vault, crafting stations and vendors are looked for for a moment after you press it, and not otherwise, as **Inventory Key** does for the inventory. The key still reaches the game.
- **Hero Key** (H) – your game's Hero key. The Hero window is looked for for a moment after you press it, and not otherwise; pressed while it's shown, its markers and buttons go at once, as with **Inventory Key**. The key still reaches the game.

Corner Icon:

- **Register Corner Icon** (on) – show the icon at the top left.
- **Corner Icon Left Click Action** (Open Inventory Cleanup) – Open Inventory Cleanup, Open Search, Toggle Display in Inventory, Open Settings or Nothing.
- **Corner Icon Right Click Action** (Toggle Display in Inventory) – the same choices. Toggle Display in Inventory turns the open window's markers on or off, as its bag does; with no window open, every allowed overlay's.

### Overlays

A box for each of Inventory, Bank, Material Storage, Vendor and Hero Equipment (the Account Vault and crafting stations are Bank or Material Storage by the tab chosen), each with:

- **Allow Inventory Overlay**, **Allow Bank Overlay**, **Allow Material Storage Overlay**, **Allow Vendor Overlay**, **Allow Hero Equipment Overlay** (on) – allow the overlay at all. Off: it's never shown, and its window isn't looked for (the Account Vault and stations only once Bank and Material Storage are both off). Its other settings are greyed out while it's off.
- **Current Overlay Status** (off) – whether the overlay's markers are shown now: the window's bag button turns it on and off. Off, the window is still followed for its bag, but its slots aren't read. It greys nothing out.
- **Marker Style** (Border and Mark) – how the overlay marks each slot. Border and Mark: a frame in the advice's colour and its letter in the bottom left corner. Border: the frame alone. Dot: a circle in the slot's top left corner. Tint: the whole slot shaded. Off: no markers; hovering a slot still shows its advice if **Show Advice by the Cursor** is on.
- **Show Advice by the Cursor** (on) – while the cursor is over a marked slot, show the advice, why, and its prices.
- **Tell Me When the Inventory Isn't Found**, **… the Vault or Station …**, **… the Vendor …**, **… the Hero Window …** (off) – after a look for that window finds nothing, say so. For checking **Inventory Key**, **Interact Key** and **Hero Key**.
- **Advice Shown** (a group, shut at first) – a checkbox for each advice: on for every advice to act on, off for Keep, No Advice and (Hero Equipment only) Currently Equipped. Off: items with that advice aren't marked, and aren't even looked for in the window, which saves work.

### Advice

Prices:

- **Trading Post Price** (Sell Listing) – Sell Listing: what listing an item gives once it sells (the lowest sell listing). Instant Sell: what selling to the highest buy order gives now; an item nobody is buying isn't advised for the Trading Post, and its notes say what a listing would give. Both after the Trading Post's 15 % fees.
- **Sell on Trading Post From (Silver)** (5) – the least an item must bring, after fees, to advise the Trading Post, unless nothing else brings anything for it.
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

- **Save Inventory Screenshots** (off) – while any markers are on, save a picture of the inventory (or the vault, station, vendor or Hero window) every few seconds, with the slots it found framed (green: marked, grey: not marked, red: empty, yellow: covered by a menu or tooltip), in the module's `screenshots` folder, each with a copy as captured (the last 10 of each). **Open Screenshots Folder** opens it.
- **Log Overlay Details** (off) – while any markers are on, write what each look at the inventory (or the vault, station, vendor or Hero window) found and how long it took to Blish HUD's log (`Documents/Guild Wars 2/addons/blishhud/logs`). For reporting slots that are marked wrongly or markers that are slow.
- **Export All Advice** – save every item on your account with its advice, the reason, other advice that also fits, notes, collections and prices (in copper) as a spreadsheet (CSV, one row per slot) in the module's `exports` folder, and show it in File Explorer. Before the API has answered, it's the last session's saved advice, without prices.

## Troubleshooting

- **"Add an API key…"** – the key needs the account, characters and inventories permissions, and Inventory Cleanup must be allowed to use it (Blish HUD's settings, API Keys, then the module's permissions).
- **"Enter the game with a character first"** – there are no saved items yet to refresh the advice for. Enter the game once and open the window.
- **Advice on unlock or collection items is missing** – allow the unlocks and progression permissions. The window's status line says which are missing.
- **"The wiki couldn't be reached"** – advice is made from the API alone until the wiki answers again. Some security software blocks Blish HUD's downloads; Blish HUD tells you if so.
- **An item I just picked up has no advice** – the GW2 API updates bags every few minutes. Press Refresh a bit later.
- **"Couldn't read … bags"** – the API didn't answer for that character this time; its bags are left out until Refresh reads them.
- **Display in Inventory shows nothing** – check **Inventory Key** matches your game's key (turn on **Tell Me When the Inventory Isn't Found** to see when a look finds nothing), or press **Toggle Display in Inventory Hotkey** with the inventory open. For the Account Vault, crafting stations and vendors, check **Interact Key**; for the Hero window, **Hero Key**, and choose its Equipment tab. Keep the picture at the window's top left on screen, and give the inventory a moment after opening or scrolling. If slots are marked wrongly, turn on **Save Inventory Screenshots**, open the inventory, and send a picture from the screenshots folder with your report.
- **The Search doesn't find my Trading Post orders, or the Trading Post view is empty** – allow the tradingpost permission. Equipment templates other than the one in use need the builds permission.
- **Markers are a frame off while I drag the inventory** – they hide while it moves and come back once it's still.

Data the module downloads (item details, game data, the wiki's) is kept in `Documents/Guild Wars 2/addons/blishhud/inventorycleanup` and fetched again after a game update or once it's a week old. Your chosen advice is in `overrides.json` there, the built-in advice list in `advice-list.json`, your saved searches in `saved-searches.json`, the Search's websites in `external-links.json`, and the list of your items from last time, with their advice, in `cache-account.json`.
