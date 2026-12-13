using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Microsoft.Xna.Framework;

namespace Bytex.InventoryCleanup.Advice
{
    /// <summary>What to do with an item, in the order the walkthrough takes them.</summary>
    internal enum AdviceKind
    {
        [Description("Deposit")] Deposit,
        [Description("Stack")] Stack,
        [Description("Use to Unlock")] UseToUnlock,
        [Description("Add to Collection")] AddToCollection,
        [Description("Open")] Open,
        [Description("Use")] Use,
        [Description("Convert at a Vendor")] Convert,
        [Description("Feed to Gobbler")] Gobbler,
        [Description("Sell to Vendor")] SellToVendor,
        [Description("Extract Upgrades")] ExtractUpgrades,
        [Description("Salvage")] Salvage,
        [Description("Sell on Trading Post")] SellOnTradingPost,
        [Description("Refine")] Refine,
        [Description("Delete")] Delete,
        [Description("Play to Use")] PlayToUse,
        [Description("Keep")] Keep,
        [Description("No Advice")] NoAdvice,
        /// <summary>Not advice: what a character wears or carries equipped, which the Search finds but nothing is advised on.</summary>
        [Description("Currently Equipped")] Equipped,
    }

    /// <summary>How each advice is shown and explained.</summary>
    internal static class Advices
    {
        /// <summary>Every advice that asks the player to do something, in walkthrough order.</summary>
        public static readonly AdviceKind[] Actions =
        {
            AdviceKind.Deposit, AdviceKind.Stack, AdviceKind.UseToUnlock, AdviceKind.AddToCollection, AdviceKind.Open,
            AdviceKind.Use, AdviceKind.Convert, AdviceKind.Gobbler, AdviceKind.SellToVendor, AdviceKind.ExtractUpgrades, AdviceKind.Salvage, AdviceKind.SellOnTradingPost,
            AdviceKind.Refine, AdviceKind.Delete, AdviceKind.PlayToUse,
        };

        public static bool IsAction(AdviceKind advice) => advice != AdviceKind.Keep && advice != AdviceKind.NoAdvice && advice != AdviceKind.Equipped;

        /// <summary>Every advice, in walkthrough order, then Keep, No Advice and Currently Equipped.</summary>
        public static readonly AdviceKind[] All = Actions.Concat(new[] { AdviceKind.Keep, AdviceKind.NoAdvice, AdviceKind.Equipped }).ToArray();

        /// <summary>
        /// Whether a slot holds equipped gear or a bag a character carries, or is an upgrade or infusion in equipped
        /// gear (a Search result of its own).
        /// </summary>
        public static bool IsEquipped(Data.Slot slot) => !slot.IsEmpty && (slot.Parent ?? slot).Place.Kind == Data.PlaceKind.Equipment;

        /// <summary>A slot's advice; Currently Equipped for equipped items, which have none; else No Advice.</summary>
        public static AdviceKind Of(Data.Slot slot) => slot.Verdict?.Advice ?? (IsEquipped(slot) ? AdviceKind.Equipped : AdviceKind.NoAdvice);

        /// <summary>
        /// Whether a slot gets a mark: every item with advice, and equipped items, but not what's simply stored in
        /// material storage (Keep there, unless the player chose it, means it's where it belongs; No Advice, none stored).
        /// </summary>
        public static bool Marked(Data.Slot slot) =>
            slot.Verdict != null ? !(slot.Place.Kind == Data.PlaceKind.Materials
                                     && (slot.Verdict.Advice == AdviceKind.NoAdvice || slot.Verdict.Advice == AdviceKind.Keep && !slot.Verdict.Chosen))
                : IsEquipped(slot);

        private static readonly Dictionary<AdviceKind, Color> Colors = new Dictionary<AdviceKind, Color>
        {
            [AdviceKind.Deposit] = new Color(0x3F, 0xA9, 0xF5),
            [AdviceKind.Stack] = new Color(0x38, 0xD9, 0xC8),
            [AdviceKind.UseToUnlock] = new Color(0x9D, 0x7B, 0xFF),
            [AdviceKind.AddToCollection] = new Color(0xFF, 0x6F, 0xB5),
            [AdviceKind.Open] = new Color(0x63, 0xD3, 0x5A),
            [AdviceKind.Use] = new Color(0xA6, 0xE8, 0x7C),
            [AdviceKind.Convert] = new Color(0x2E, 0xB8, 0x9A),
            [AdviceKind.Gobbler] = new Color(0xD0, 0x5C, 0xF2),
            [AdviceKind.SellToVendor] = new Color(0xC4, 0xC4, 0xC4),
            [AdviceKind.ExtractUpgrades] = new Color(0xD6, 0xF2, 0x6B),
            [AdviceKind.Salvage] = new Color(0xFF, 0x8C, 0x32),
            [AdviceKind.SellOnTradingPost] = new Color(0xFF, 0xD0, 0x1A),
            [AdviceKind.Refine] = new Color(0xC9, 0x95, 0x6B),
            [AdviceKind.Delete] = new Color(0xFF, 0x4A, 0x4A),
            [AdviceKind.PlayToUse] = new Color(0x8A, 0xB4, 0xC8),
            [AdviceKind.Keep] = new Color(0xE8, 0xDC, 0xB0),
            [AdviceKind.NoAdvice] = new Color(0x6B, 0x7A, 0x8F),
            [AdviceKind.Equipped] = new Color(0x5B, 0x6C, 0xFF),
        };

        public static Color ColorOf(AdviceKind advice) => Colors[advice];

        // The enum's own [Description]s, read once: labels are drawn every frame.
        private static readonly Dictionary<AdviceKind, string> Labels = System.Enum.GetValues(typeof(AdviceKind)).Cast<AdviceKind>()
            .ToDictionary(a => a, a => typeof(AdviceKind).GetField(a.ToString())
                .GetCustomAttributes(typeof(DescriptionAttribute), false).OfType<DescriptionAttribute>().FirstOrDefault()?.Description ?? a.ToString());

        /// <summary>The advice's Title Case name ("Sell on Trading Post"), its <see cref="DescriptionAttribute"/>.</summary>
        public static string Label(AdviceKind advice) => Labels[advice];

        /// <summary>A one- or two-letter mark for the corner of a slot.</summary>
        public static string Glyph(AdviceKind advice) => advice switch
        {
            AdviceKind.Deposit => "D",
            AdviceKind.Stack => "St",
            AdviceKind.UseToUnlock => "U",
            AdviceKind.AddToCollection => "C",
            AdviceKind.Open => "O",
            AdviceKind.Use => "Us",
            AdviceKind.Convert => "Cv",
            AdviceKind.Gobbler => "G",
            AdviceKind.SellToVendor => "V",
            AdviceKind.ExtractUpgrades => "E",
            AdviceKind.Salvage => "S",
            AdviceKind.SellOnTradingPost => "TP",
            AdviceKind.Refine => "R",
            AdviceKind.Delete => "X",
            AdviceKind.PlayToUse => "P",
            AdviceKind.Keep => "K",
            AdviceKind.NoAdvice => "N",
            AdviceKind.Equipped => "Eq",
            _ => "",
        };

        /// <summary>What the walkthrough tells the player to do for this step.</summary>
        public static string Instruction(AdviceKind advice) => advice switch
        {
            AdviceKind.Deposit => "Open each character's bags below and press Deposit All Materials (the button at the inventory's top right), or right-click an item and choose Deposit Material.",
            AdviceKind.Stack => "Move these into one place, so each makes as few stacks as it can: the bank, the shared slots or one character.",
            AdviceKind.UseToUnlock => "Double-click these to add them to your account. They're not unlocked yet.",
            AdviceKind.AddToCollection => "These are parts of collections you haven't finished. Double-click them, or keep them until the collection's done.",
            AdviceKind.Open => "Double-click these to open them.",
            AdviceKind.Use => "Double-click these to turn them into what they give (luck, karma, currencies, unlocks).",
            AdviceKind.Convert => "Take these to the vendor that exchanges them for something else; each one's tooltip says which.",
            AdviceKind.Gobbler => "Double-click the gobbler each tooltip names and trade these in. Most take only a few trades a day, and they take from your bank and material storage too.",
            AdviceKind.SellToVendor => "Sell these to any vendor: they're junk, or only worth their vendor price.",
            AdviceKind.ExtractUpgrades => "Take the runes, sigils or infusions out of these first, with an Upgrade Extractor or a Black Lion Salvage Kit: they're worth more than the gear.",
            AdviceKind.Salvage => "Salvage these for materials: worth more than a vendor pays, and they sell for too little on the Trading Post, or can't go there. Each one's tooltip says which salvage kit to use.",
            AdviceKind.SellOnTradingPost => "List these on the Trading Post (the Black Lion Trading Company): they sell for more there.",
            AdviceKind.Refine => "Refine these at a crafting station, into what's worth more than they are.",
            AdviceKind.Delete => "These have no use left and can't be sold or salvaged. Drag them out of your bags to destroy them.",
            AdviceKind.PlayToUse => "These are used in play: at an event, a vendor or a place. Each one's description says where.",
            AdviceKind.Keep => "Keep these.",
            _ => "",
        };

        /// <summary>Copper as the game writes it: "1g 20s 33c", leaving out leading zeros.</summary>
        public static string Coins(int copper)
        {
            if (copper <= 0) return "0c";
            var parts = new List<string>();
            if (copper >= 10000) parts.Add((copper / 10000).ToString("N0", CultureInfo.CurrentCulture) + "g");
            if (copper >= 100 && copper / 100 % 100 > 0) parts.Add(copper / 100 % 100 + "s");
            if (copper % 100 > 0) parts.Add(copper % 100 + "c");
            return string.Join(" ", parts);
        }
    }

    /// <summary>A set of advice kinds (the ones a player hid from an overlay or the Search), as bits; safe to share between threads.</summary>
    internal readonly struct AdviceSet : IEquatable<AdviceSet>
    {
        private readonly int _bits;

        private AdviceSet(int bits) => _bits = bits;

        public static readonly AdviceSet None = default;
        public static readonly AdviceSet All = new AdviceSet(~0);

        public bool IsEmpty => _bits == 0;
        public bool Contains(AdviceKind advice) => (_bits & (1 << (int)advice)) != 0;
        public AdviceSet With(AdviceKind advice) => new AdviceSet(_bits | (1 << (int)advice));
        /// <summary>The advice in both sets.</summary>
        public AdviceSet Intersect(AdviceSet other) => new AdviceSet(_bits & other._bits);

        public bool Equals(AdviceSet other) => _bits == other._bits;
        public override bool Equals(object obj) => obj is AdviceSet other && Equals(other);
        public override int GetHashCode() => _bits;
        public static bool operator ==(AdviceSet a, AdviceSet b) => a._bits == b._bits;
        public static bool operator !=(AdviceSet a, AdviceSet b) => a._bits != b._bits;
    }

    /// <summary>One material salvaging an item gives, on average.</summary>
    internal sealed class SalvagePart
    {
        /// <summary>Its game id; 0 if the wiki didn't say.</summary>
        public int ItemId;
        public string Name;
        /// <summary>How many one salvage gives on average, as the estimate counts it; 0 if it isn't counted.</summary>
        public double Amount;
        /// <summary>One's Trading Post value after fees, in copper; null if it isn't counted.</summary>
        public int? Each;
    }

    /// <summary>What to do with one slot's item, and why.</summary>
    internal sealed class Verdict
    {
        public AdviceKind Advice;
        /// <summary>One sentence: why.</summary>
        public string Reason;
        /// <summary>More to know: contents, uses, collection, festival, warnings.</summary>
        public List<string> Notes = new List<string>();
        /// <summary>The player chose this advice for the item (Always Keep or Set Advice).</summary>
        public bool Chosen;
        /// <summary>Other advice that also fits, each with its own reason, shown under the main one; never null.</summary>
        public List<Verdict> Also = new List<Verdict>();
        /// <summary>The collections that still want it (wiki page names), for See Collection; null if none.</summary>
        public List<string> Collections;

        /// <summary>For one item, in copper: what a vendor pays; null if it can't be sold to one.</summary>
        public int? Vendor;
        /// <summary>For one item, in copper, after the Trading Post's fees; null if it can't be traded.</summary>
        public int? TradingPost;
        /// <summary>For one item, in copper, before fees: the lowest sell listing; null if there's none or it can't be traded.</summary>
        public int? TradingPostSell;
        /// <summary>For one item, in copper, before fees: the highest buy order; null if there's none or it can't be traded.</summary>
        public int? TradingPostBuy;
        /// <summary>For one item, in copper: what salvaging it gives, roughly; null if unknown.</summary>
        public int? SalvageEstimate;
        /// <summary>What <see cref="SalvageEstimate"/> is made of, and what else salvaging gives; null if unknown.</summary>
        public List<SalvagePart> SalvageParts;

        public Verdict(AdviceKind advice, string reason)
        {
            Advice = advice;
            Reason = reason;
        }
    }
}
