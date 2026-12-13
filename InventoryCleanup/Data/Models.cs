using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bytex.InventoryCleanup.Advice;
using Newtonsoft.Json;

namespace Bytex.InventoryCleanup.Data
{
    /// <summary>
    /// Where items are kept. Everything from <see cref="Equipment"/> on is only searched, never advised on: those places
    /// are in <see cref="AccountSnapshot.SearchOnly"/>, not <see cref="AccountSnapshot.Places"/>.
    /// </summary>
    internal enum PlaceKind { Character, SharedSlots, Bank, Materials, Equipment, LegendaryArmory, TradingPostDelivery, SellOrders, BuyOrders }

    /// <summary>One of the account's storage places: a character's bags, the shared slots, the bank or the material storage.</summary>
    internal sealed class Place
    {
        public PlaceKind Kind;
        /// <summary>The character's name, or "Shared Slots", "Bank", "Material Storage".</summary>
        public string Name;
        /// <summary>Characters only: their profession ("Necromancer"); null if unknown.</summary>
        public string Profession;
        public List<Section> Sections = new List<Section>();
        /// <summary>Characters only: what they wear and carry equipped (gear, gathering tools, bags); null if unknown.</summary>
        public Place Equipment;
        /// <summary>Characters only: bag slots with no bag in them.</summary>
        public int EmptyBagSlots;

        public IEnumerable<Slot> Slots => Sections.SelectMany(s => s.Slots);

        /// <summary>Never advised on; no view of its own in the window, except the Trading Post's (see <see cref="OnTradingPost"/>).</summary>
        public bool SearchOnly => Kind >= PlaceKind.Equipment;

        /// <summary>The delivery box, sell orders or buy orders: shown together in the window's Trading Post view.</summary>
        public bool OnTradingPost => Kind == PlaceKind.TradingPostDelivery || Kind == PlaceKind.SellOrders || Kind == PlaceKind.BuyOrders;

        public override string ToString() => Name;
    }

    /// <summary>A group of slots shown under one heading: a bag, a bank tab or a material category.</summary>
    internal sealed class Section
    {
        /// <summary>The titles of a character's <see cref="PlaceKind.Equipment"/> sections.</summary>
        public const string EquippedGear = "Equipped Gear", EquippedBags = "Equipped Bags";

        public Place Place;
        public string Title;
        /// <summary>A bag's own item id, for its icon; 0 if none.</summary>
        public int IconItemId;
        public List<Slot> Slots = new List<Slot>();
    }

    /// <summary>One slot, and what's in it. Empty slots have item id 0.</summary>
    internal sealed class Slot
    {
        public Place Place;
        public Section Section;
        /// <summary>The slot's place in its section, from 0.</summary>
        public int Index;
        public int ItemId;
        public int Count;
        public int? Charges;
        public int? Skin;
        public List<int> Upgrades;
        public List<int> Infusions;
        /// <summary>"Account" or "Character" when the item in this slot is bound; null when it isn't.</summary>
        public string Binding;
        public string BoundTo;
        /// <summary>Equipment only: the equipment templates it's in (from 1); null if none or unknown.</summary>
        public List<int> Tabs;
        /// <summary>Equipped gear only: the API's slot it's in ("Helm", "WeaponA1"); null otherwise.</summary>
        public string EquipSlot;
        /// <summary>Equipped gear only: worn now, not only in another equipment template.</summary>
        public bool EquippedNow;
        /// <summary>Equipped gear only: from the Legendary Armory, which lists it itself, so it isn't searched here.</summary>
        public bool FromArmory;
        /// <summary>Trading Post orders only: the price of each, in copper.</summary>
        public int? Price;
        /// <summary>Search results only: the gear this upgrade or infusion is in; null for an item in a slot of its own.</summary>
        public Slot Parent;

        /// <summary>What to do with it, made by <see cref="Advisor"/> and put in place by the loader; null for empty slots.</summary>
        public Verdict Verdict;

        public bool IsEmpty => ItemId == 0;

        /// <summary>The upgrades (runes, sigils) and then the infusions in it; none for most items.</summary>
        public IEnumerable<int> UpgradeIds =>
            (Upgrades ?? Enumerable.Empty<int>()).Concat(Infusions ?? Enumerable.Empty<int>());

        /// <summary>Where it is, for tooltips: "Bank, tab 2", "Aria, bag 1".</summary>
        public string WhereText => EquipSlot != null ? $"{Place.Name}, equipped: {EquipSlots.Label(EquipSlot)}"
            : Place.Kind == PlaceKind.Character || Place.Kind == PlaceKind.Bank || Place.Kind == PlaceKind.Equipment
                ? $"{Place.Name}, {Section.Title}" : Place.Name;
    }

    /// <summary>The character's equipment slots, as the GW2 API names them, in the game's order, with their names and groups.</summary>
    internal static class EquipSlots
    {
        public const string Armor = "Armor", Weapons = "Weapons", Trinkets = "Trinkets", Gathering = "Gathering Tools",
            JadeBot = "Jade Bot", Other = "Other";

        private static readonly (string slot, string label, string group)[] All =
        {
            ("Helm", "Head", Armor), ("Shoulders", "Shoulders", Armor), ("Coat", "Chest", Armor), ("Gloves", "Hands", Armor),
            ("Leggings", "Legs", Armor), ("Boots", "Feet", Armor), ("HelmAquatic", "Aquatic Headgear", Armor),
            ("WeaponA1", "Weapon Set 1, Main Hand", Weapons), ("WeaponA2", "Weapon Set 1, Off Hand", Weapons),
            ("WeaponB1", "Weapon Set 2, Main Hand", Weapons), ("WeaponB2", "Weapon Set 2, Off Hand", Weapons),
            ("WeaponAquaticA", "Aquatic Weapon 1", Weapons), ("WeaponAquaticB", "Aquatic Weapon 2", Weapons),
            ("Backpack", "Back", Trinkets), ("Accessory1", "Accessory 1", Trinkets), ("Accessory2", "Accessory 2", Trinkets),
            ("Amulet", "Amulet", Trinkets), ("Ring1", "Ring 1", Trinkets), ("Ring2", "Ring 2", Trinkets), ("Relic", "Relic", Trinkets),
            ("Sickle", "Harvesting Sickle", Gathering), ("Axe", "Logging Axe", Gathering), ("Pick", "Mining Pick", Gathering),
            ("FishingRod", "Fishing Rod", Gathering), ("FishingBait", "Fishing Bait", Gathering), ("FishingLure", "Fishing Lure", Gathering),
            ("PowerCore", "Jade Bot Core", JadeBot), ("SensoryArray", "Sensory Array", JadeBot), ("ServiceChip", "Service Chip", JadeBot),
            ("JadeBotSkin", "Jade Bot Skin", JadeBot),
        };

        /// <summary>The groups, in the game's order.</summary>
        public static readonly string[] Groups = { Armor, Weapons, Trinkets, Gathering, JadeBot, Other };

        private static int Find(string slot) => Array.FindIndex(All, s => string.Equals(s.slot, slot, StringComparison.OrdinalIgnoreCase));

        /// <summary>"Head", "Weapon Set 1, Main Hand"; an unknown slot's own name, spaced.</summary>
        public static string Label(string slot)
        {
            int i = Find(slot);
            return i >= 0 ? All[i].label : System.Text.RegularExpressions.Regex.Replace(slot ?? "", "(?<=[a-z])(?=[A-Z0-9])", " ");
        }

        public static string GroupOf(string slot)
        {
            int i = Find(slot);
            return i >= 0 ? All[i].group : Other;
        }

        /// <summary>For sorting: the slot's place in the game's order; unknown ones last.</summary>
        public static int Order(string slot)
        {
            int i = Find(slot);
            return i >= 0 ? i : All.Length;
        }
    }

    /// <summary>How an item in a slot is bound, in the game's words.</summary>
    internal static class Bindings
    {
        /// <summary>Bound now: by the slot's own binding, else the item's flags. "Soulbound to Aria", "Account Bound"; null if not.</summary>
        public static string Bound(Slot slot, ItemInfo item)
        {
            if (slot.Binding == "Character" || item != null && item.HasFlag("SoulbindOnAcquire"))
                return string.IsNullOrEmpty(slot.BoundTo) ? "Soulbound" : $"Soulbound to {slot.BoundTo}";
            if (slot.Binding == "Account" || item != null && item.HasFlag("AccountBound")) return "Account Bound";
            return null;
        }

        /// <summary>The tooltip's line: <see cref="Bound"/>, else how it binds once used; null if neither.</summary>
        public static string Text(Slot slot, ItemInfo item)
        {
            string bound = Bound(slot, item);
            if (bound != null || item == null) return bound;
            if (item.HasFlag("SoulBindOnUse")) return "Soulbound on Use";
            if (item.HasFlag("AccountBindOnUse")) return "Account Bound on Use";
            return null;
        }
    }

    /// <summary>An item's details from the GW2 API's /v2/items, only the parts the advice needs.</summary>
    internal sealed class ItemInfo
    {
        [JsonProperty("id")] public int Id { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("type")] public string Type { get; set; }
        [JsonProperty("rarity")] public string Rarity { get; set; }
        [JsonProperty("level")] public int Level { get; set; }
        [JsonProperty("vendor_value")] public int VendorValue { get; set; }
        [JsonProperty("flags")] public List<string> Flags { get; set; }
        [JsonProperty("description")] public string Description { get; set; }
        [JsonProperty("icon")] public string Icon { get; set; }
        [JsonProperty("chat_link")] public string ChatLink { get; set; }
        [JsonProperty("default_skin")] public int? DefaultSkin { get; set; }
        [JsonProperty("details")] public ItemDetails Details { get; set; }

        public bool HasFlag(string flag) => Flags != null && Flags.Contains(flag);

        /// <summary>Bound to the account or character from the start, so it can't go on the Trading Post.</summary>
        public bool AlwaysBound => HasFlag("AccountBound") || HasFlag("SoulbindOnAcquire");

        public bool IsEquipment => Type == "Armor" || Type == "Weapon" || Type == "Back" || Type == "Trinket";

        /// <summary>The icon's asset id: the number its render service file is named by, or 0.</summary>
        public int AssetId => AssetIdOf(Icon);

        public static int AssetIdOf(string icon)
        {
            if (string.IsNullOrEmpty(icon)) return 0;
            string file = Path.GetFileNameWithoutExtension(icon);
            return int.TryParse(file, out int id) ? id : 0;
        }
    }

    internal sealed class ItemDetails
    {
        [JsonProperty("type")] public string Type { get; set; }
        /// <summary>Armor only: Light, Medium, Heavy or Clothing.</summary>
        [JsonProperty("weight_class")] public string WeightClass { get; set; }
        [JsonProperty("unlock_type")] public string UnlockType { get; set; }
        [JsonProperty("recipe_id")] public int? RecipeId { get; set; }
        [JsonProperty("extra_recipe_ids")] public List<int> ExtraRecipeIds { get; set; }
        [JsonProperty("color_id")] public int? ColorId { get; set; }
        [JsonProperty("skins")] public List<int> Skins { get; set; }
        [JsonProperty("minipet_id")] public int? MinipetId { get; set; }
        /// <summary>Bags only: how many slots it has.</summary>
        [JsonProperty("size")] public int? Size { get; set; }
        /// <summary>Bags only: an invisible bag, whose contents aren't sorted, sold or deposited.</summary>
        [JsonProperty("no_sell_or_sort")] public bool NoSellOrSort { get; set; }
    }

    /// <summary>Trading Post prices of one item, in copper.</summary>
    internal sealed class Price
    {
        /// <summary>The highest buy order: what selling it right now gives, before fees.</summary>
        public int Buy;
        /// <summary>The lowest sell listing: what listing it to sell gives, before fees.</summary>
        public int Sell;
    }

    /// <summary>A recipe that uses an item, from /v2/recipes.</summary>
    internal sealed class RecipeUse
    {
        [JsonProperty("id")] public int Id { get; set; }
        [JsonProperty("type")] public string Type { get; set; }
        [JsonProperty("output_item_id")] public int OutputItemId { get; set; }
        [JsonProperty("output_item_count")] public int OutputItemCount { get; set; }
        [JsonProperty("ingredients")] public List<Ingredient> Ingredients { get; set; }

        public bool IsRefinement => Type != null && (Type.StartsWith("Refinement", StringComparison.Ordinal) || Type == "IngredientCooking");
    }

    internal sealed class Ingredient
    {
        [JsonProperty("type")] public string Type { get; set; }
        [JsonProperty("id")] public int Id { get; set; }
        [JsonProperty("count")] public int Count { get; set; }
    }

    /// <summary>A collection (an achievement with item parts) that wants an item.</summary>
    internal sealed class CollectionUse
    {
        [JsonProperty("a")] public int AchievementId { get; set; }
        [JsonProperty("n")] public string Name { get; set; }
        /// <summary>The item's place among the achievement's parts (bits).</summary>
        [JsonProperty("b")] public int Bit { get; set; }
    }

    /// <summary>What an unlock item unlocks on the account, for the kinds /v2/items doesn't say directly.</summary>
    internal enum UnlockKind { Novelty, Glider, MailCarrier, Finisher, Outfit, Mini }

    /// <summary>
    /// What ordinary gear salvages into, from the wiki, for gear whose own page doesn't say: each basic material's
    /// "Salvaged from" levels and kinds of gear, and the Salvage page's weapons that give logs, ore or either.
    /// </summary>
    internal sealed class SalvageRules
    {
        [JsonProperty("m")] public List<SalvageRule> Materials { get; set; } = new List<SalvageRule>();
        /// <summary>A weapon type (lower case, no spaces) to "log", "ore" or "both".</summary>
        [JsonProperty("w")] public Dictionary<string, string> Weapons { get; set; } = new Dictionary<string, string>();
    }

    /// <summary>A festival's run this year, from the wiki's release calendar ("A Very Merry Wintersday 2026").</summary>
    internal sealed class Festival
    {
        [JsonProperty("n")] public string Name { get; set; }
        /// <summary>Its first day, UTC.</summary>
        [JsonProperty("s")] public DateTime Start { get; set; }
        /// <summary>Its last day, UTC (it ends during that day).</summary>
        [JsonProperty("e")] public DateTime End { get; set; }
    }

    /// <summary>One "Salvaged from" line of a material's wiki page: "Level 0-23 weapons and heavy armor".</summary>
    internal sealed class SalvageRule
    {
        [JsonProperty("p")] public string Page { get; set; }
        [JsonProperty("id")] public int Id { get; set; }
        [JsonProperty("min")] public int MinLevel { get; set; }
        [JsonProperty("max")] public int MaxLevel { get; set; }
        /// <summary>Among "weapon", "light armor", "medium armor", "heavy armor", "back item", "trinket".</summary>
        [JsonProperty("k")] public List<string> Kinds { get; set; } = new List<string>();
    }

    /// <summary>What the wiki knows about an item that the API doesn't.</summary>
    internal sealed class WikiItem
    {
        /// <summary>The item's wiki page.</summary>
        [JsonProperty("p")] public string Page { get; set; }
        /// <summary>The materials salvaging it can give (wiki page names), if it can be salvaged.</summary>
        [JsonProperty("s")] public List<string> SalvagesInto { get; set; }
        /// <summary>"None" if it can't be salvaged; else the kind of salvage (Standard, Ascended, …): the first of <see cref="SalvageTypes"/>.</summary>
        [JsonProperty("st")] public string SalvageType { get; set; }
        /// <summary>Every kind of salvage it allows (Standard, Research, …); null if the wiki gives none.</summary>
        [JsonProperty("sts")] public List<string> SalvageTypes { get; set; }
        /// <summary>The collections it's part of (wiki page names).</summary>
        [JsonProperty("c")] public List<string> Collections { get; set; }
        /// <summary>The festival it's for ("Halloween"), or null.</summary>
        [JsonProperty("e")] public string SeasonalEvent { get; set; }
        /// <summary>It can't be got any more.</summary>
        [JsonProperty("h")] public bool Historical { get; set; }
        /// <summary>Recipes it's an ingredient of, as "type: output page" (Mystic Forge, Homestead Decoration, …).</summary>
        [JsonProperty("u")] public List<string> UsedIn { get; set; }
        /// <summary>Containers only: what's in it, as "quantity name (chance)".</summary>
        [JsonProperty("k")] public List<string> Contents { get; set; }
        /// <summary>Containers only: the same contents, each by its wiki page, for valuing them; null if not asked.</summary>
        [JsonProperty("kp")] public List<ContentPart> ContentParts { get; set; }
        /// <summary>Sold in the Gem Store.</summary>
        [JsonProperty("g")] public bool GemStore { get; set; }
        /// <summary>Vendors that take it in exchange for something else (a few); empty if none, null if not asked.</summary>
        [JsonProperty("x")] public List<string> ExchangedAt { get; set; }
        /// <summary>What those vendors give for it, a few offers each; empty if none, null if not asked.</summary>
        [JsonProperty("o")] public List<VendorOffers> Offers { get; set; }
    }

    /// <summary>What one vendor gives in exchange for an item, from the wiki's vendor records.</summary>
    internal sealed class VendorOffers
    {
        [JsonProperty("v")] public string Vendor { get; set; }
        /// <summary>How many of the vendor's offers take the item.</summary>
        [JsonProperty("n")] public int Count { get; set; }
        /// <summary>The first few of them.</summary>
        [JsonProperty("o")] public List<ExchangeOffer> First { get; set; } = new List<ExchangeOffer>();
    }

    /// <summary>One vendor offer that takes the item.</summary>
    internal sealed class ExchangeOffer
    {
        /// <summary>What it gives (a wiki page).</summary>
        [JsonProperty("g")] public string Gives { get; set; }
        /// <summary>How many it gives.</summary>
        [JsonProperty("q")] public int GivesCount { get; set; } = 1;
        /// <summary>How many of the item it takes, as the wiki writes it.</summary>
        [JsonProperty("t")] public string Takes { get; set; }
        /// <summary>What else it costs ("50 Lump of Mistonium"); null if nothing.</summary>
        [JsonProperty("w")] public List<string> With { get; set; }
    }

    /// <summary>One thing a container gives, from the wiki.</summary>
    internal sealed class ContentPart
    {
        /// <summary>Its wiki page.</summary>
        [JsonProperty("p")] public string Page { get; set; }
        /// <summary>How many it gives, on average ("1-3" is 2).</summary>
        [JsonProperty("q")] public double Quantity { get; set; }
        /// <summary>Always given, rather than by chance.</summary>
        [JsonProperty("g")] public bool Guaranteed { get; set; }
    }

    /// <summary>A material storage category, from /v2/materials, with its materials in the game's order.</summary>
    internal sealed class MaterialCategory
    {
        [JsonProperty("id")] public int Id { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("items")] public List<int> Items { get; set; }
        [JsonProperty("order")] public int Order { get; set; }
    }
}
