# Inventory Cleanup

Inventory Cleanup tells you what to do with every item you have: deposit it in material storage, put its stacks together, use it to unlock something, open it, sell it to a vendor or on the Trading Post, salvage it, take its upgrades out first, refine it, or keep it. Each piece of advice says why, with the item's prices.

The advice is worked out from data, not from lists typed in by hand. Item details, flags and Trading Post prices come from the GW2 API. Your API key shows which recipes, dyes, skins, miniatures, novelties, outfits, gliders, mail carriers and finishers you've already unlocked, and which collections you've finished. The official wiki adds what salvaging gives, festival items, items that can't be got again, Mystic Forge and Homestead recipes, and what's in containers. New items are understood as soon as the API and the wiki know them.

The Inventory Cleanup window copies your storage: every character's bags, your shared slots, your bank and your material storage, laid out as in the game, with a character's bags shown, hidden, or collapsed to just the slots with an item, and what each character wears under its bags. Every item has a coloured mark for its advice, and hovering shows the details. The walkthrough takes you through it step by step, from depositing materials to deleting what's left and the items you use in play, for everywhere or just one place. Click an item there to see where it is.

Display in Inventory colours the slots of the game's own inventory by their advice, and of the Account Vault and crafting stations: your bags, bank and material storage. On a vendor's Sell tab it marks each item you could sell, and in the Hero window's Equipment tab the gear in your bags. It works with bags shown or hidden, at any window size, and when you've scrolled. Hover a slot to see what to do with it, next to the cursor. The inventory, bank, material storage, vendor and Hero equipment markers are each turned on and off on their own, by a bag next to the window's Deposit All Materials or close button (it can be hidden in the settings), and each can be turned off for good in the settings so its window is never looked for. Each also has its own marker style and its own choice of which advice to mark (by default, everything to act on); advice left out isn't even looked for. Your bags are predicted from the API, and every slot is checked against its icon, so items you've moved since the API's last update are still found.

Search finds any item anywhere on your account as you type: every character's bags and equipped gear (with the runes, sigils and infusions in it), the shared slots, bank, material storage, Legendary Armory, and the Trading Post's delivery box and orders. Search by name, id or chat code, filter by type, rarity, place and binding, group by place or merge stacks, sort by name, count, rarity or value, and save searches to run again with one click (changing one keeps the saved one as it was, until you update it). Click a result to see where it is.

Choose your own advice for any item (Always Keep, or any other) by right-clicking it in the window, and change it later in the settings' Kept Items tab. Your choice is used wherever you have it. Crafting materials and anything used in crafting are never advised for deleting.

## How to Use

1. Add an API key with the account, characters and inventories permissions in Blish HUD's settings (API Keys), and allow Inventory Cleanup to use it. Allow unlocks and progression too, for advice on unlock items and collection items, and tradingpost and builds for the Search.
2. Left-click the Inventory Cleanup icon at the top left to open the window. Start with Walkthrough, or pick the bank, the material storage, the shared slots or a character on the left.
3. Choose Search at the top of the list (or press Search Hotkey) and type to find an item anywhere on your account. Your saved searches are in the dropdown at its top. Click the coloured chips at the top to show only some advice. Right-click an item to keep it, choose its advice, copy its chat link or open its wiki page.
4. Open your inventory in game with your Inventory key and click the bag next to Deposit All Materials (or right-click the icon) to turn on its markers. If your key isn't I, set Inventory Key in the settings. At a banker, a crafting station or a vendor the bag is shown after your Interact key (set Interact Key if it isn't F), next to the window's close button, and turns that window's markers on; at a vendor, choose its Sell tab. In the Hero window (your Hero key, set Hero Key if it isn't H), choose its Equipment tab. If the inventory a vendor opens isn't marked, press Toggle Display in Inventory Hotkey, which also turns every open window's markers on or off together. The Refresh button next to the bag reads your bags again.

The GW2 API updates your bags every few minutes, so very recent changes may not show yet; press Refresh to read them again.

## Credits

The advice follows the rules of zwei2stein's gw2stacks and MetaForge's Inventory Cleanup, read from the API and the wiki instead of item lists.

Found a bug or have an idea? [Open an issue on GitHub](https://github.com/bytex222/BlishHud-Modules/issues).
