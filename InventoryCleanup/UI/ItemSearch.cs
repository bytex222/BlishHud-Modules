using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Bytex.InventoryCleanup.Advice;
using Bytex.InventoryCleanup.Data;
using Gw2Sharp.ChatLinks;
using Newtonsoft.Json;

namespace Bytex.InventoryCleanup.UI
{
    /// <summary>How search results are grouped.</summary>
    public enum SearchGrouping
    {
        [Description("By Place")] ByPlace,
        [Description("By Place, Merged")] ByPlaceMerged,
        [Description("Merged")] Merged,
    }

    /// <summary>The order of results within each group.</summary>
    public enum SearchSort
    {
        [Description("Place Order")] PlaceOrder,
        [Description("Name")] Name,
        [Description("Count")] Count,
        [Description("Rarity")] Rarity,
        [Description("Value")] Value,
    }

    /// <summary>Whether results are bound.</summary>
    public enum BindingFilter
    {
        [Description("Any Binding")] Any,
        [Description("Account Bound")] AccountBound,
        [Description("Soulbound")] Soulbound,
        [Description("Not Bound")] NotBound,
    }

    /// <summary>What to search for: the text and the filters, as the Search view shows them and saved searches keep them.</summary>
    internal sealed class SearchQuery
    {
        [JsonProperty("text")] public string Text { get; set; } = "";
        /// <summary>The item's type (/v2/items "type"), or null for any.</summary>
        [JsonProperty("type")] public string Type { get; set; }
        /// <summary>The item's subtype (its details' "type"), or null for any.</summary>
        [JsonProperty("subtype")] public string Subtype { get; set; }
        [JsonProperty("rarity")] public string Rarity { get; set; }
        /// <summary>A place's group name (a character, "Bank", …), or null for everywhere.</summary>
        [JsonProperty("place")] public string Place { get; set; }
        [JsonProperty("binding")] public BindingFilter Binding { get; set; }
        [JsonProperty("grouping")] public SearchGrouping Grouping { get; set; }
        [JsonProperty("sort")] public SearchSort Sort { get; set; }

        [JsonIgnore] public bool HasFilters => Type != null || Subtype != null || Rarity != null || Place != null || Binding != BindingFilter.Any;

        /// <summary>Nothing to search for: no text and no filter.</summary>
        [JsonIgnore] public bool IsEmpty => string.IsNullOrWhiteSpace(Text) && !HasFilters;

        public SearchQuery Clone() => (SearchQuery)MemberwiseClone();

        /// <summary>A name for it, for the window's list of saved searches.</summary>
        [JsonIgnore]
        public string Label
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(Text)) parts.Add(Text.Trim());
                if (Rarity != null) parts.Add(Rarity);
                if (Subtype != null) parts.Add(ItemSearch.Spaced(Subtype));
                else if (Type != null) parts.Add(ItemSearch.Spaced(Type));
                if (Binding != BindingFilter.Any) parts.Add(ItemSearch.Describe(Binding));
                if (Place != null) parts.Add("in " + Place);
                return parts.Count == 0 ? "Everything" : string.Join(", ", parts);
            }
        }
    }

    /// <summary>The settings that change what's searched.</summary>
    internal sealed class SearchOptions
    {
        public bool Descriptions;
        public bool EquippedGear = true;
        public bool EquippedBags = true;
        public bool LegendaryArmory = true;
        public bool TradingPost = true;
    }

    /// <summary>One heading's results.</summary>
    internal sealed class SearchGroup
    {
        public string Title;
        /// <summary>The results, as slots: real ones, upgrades in gear (<see cref="Slot.Parent"/>), or merged stand-ins.</summary>
        public List<Slot> Slots = new List<Slot>();
        /// <summary>How many items, all stacks counted.</summary>
        public long Total;
    }

    internal sealed class SearchResults
    {
        public List<SearchGroup> Groups = new List<SearchGroup>();
        /// <summary>The slots each merged result stands for.</summary>
        public Dictionary<Slot, List<Slot>> Merged = new Dictionary<Slot, List<Slot>>();
        /// <summary>Every matching slot, before merging.</summary>
        public List<Slot> Hits = new List<Slot>();

        public long Total => Hits.Sum(s => (long)Math.Max(1, s.Count));

        /// <summary>The line above the results: "1,262 Mithril Ore in 4 places", "37 results in 6 places".</summary>
        public string Summary(CleanupResult result)
        {
            if (Hits.Count == 0) return "Nothing found.";
            int places = Hits.Select(s => ItemSearch.GroupName(s.Place)).Distinct().Count();
            string where = places == 1 ? $"in {ItemSearch.GroupName(Hits[0].Place)}" : $"in {places} places";
            var ids = Hits.Select(s => s.ItemId).Distinct().ToList();
            long value = Hits.Sum(s => (long)ItemSearch.UnitValue(result, s) * Math.Max(1, s.Count));
            string worth = value > 0 ? $", worth about {Advices.Coins((int)Math.Min(int.MaxValue, value))}" : "";
            if (ids.Count == 1)
                return $"{Total:N0} {result.Item(ids[0])?.Name ?? $"of item {ids[0]}"} {where}{worth}";
            return $"{Hits.Count:N0} {(Hits.Count == 1 ? "result" : "results")} ({ids.Count:N0} different {(ids.Count == 1 ? "item" : "items")}, {Total:N0} in all) {where}{worth}";
        }
    }

    /// <summary>
    /// Finds items anywhere on the account: every character's bags and equipped gear (with the upgrades and infusions in
    /// it), the shared slots, bank, material storage, Legendary Armory, and the Trading Post's delivery box and orders.
    /// Pure logic, no controls.
    /// </summary>
    internal static class ItemSearch
    {
        private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;
        private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        private static readonly Regex ChatCode = new Regex(@"\[&[A-Za-z0-9+/=]+\]");
        private static readonly Regex Id = new Regex(@"^#?(\d+)$");
        private static readonly Regex Phrase = new Regex("\"([^\"]*)\"?|(\\S+)");

        private static readonly string[] Rarities = { "Junk", "Basic", "Fine", "Masterwork", "Rare", "Exotic", "Ascended", "Legendary" };

        public static IReadOnlyList<string> RarityOrder => Rarities;

        /// <summary>A character's bags and equipment are both under the character's name.</summary>
        public static string GroupName(Place place) => place.Name;

        /// <summary>Finds and groups in one go: <see cref="Find"/>, those whose advice is shown, then <see cref="Group"/>.</summary>
        public static SearchResults Run(CleanupResult result, SearchQuery query, SearchOptions options, Func<Slot, bool> adviceShown) =>
            Group(result, query, Find(result, query, options).Where(adviceShown).ToList());

        /// <summary>Every slot the query matches, upgrades and infusions in gear each one of their own, in the game's order.</summary>
        public static List<Slot> Find(CleanupResult result, SearchQuery query, SearchOptions options)
        {
            var hits = new List<Slot>();
            if (result == null || query.IsEmpty) return hits;
            var match = Matcher(query.Text, options.Descriptions);

            foreach (var place in Places(result, options))
            {
                if (query.Place != null && GroupName(place) != query.Place) continue;
                foreach (var section in place.Sections)
                {
                    if (place.Kind == PlaceKind.Equipment
                        && (section.Title == Section.EquippedGear && !options.EquippedGear || section.Title == Section.EquippedBags && !options.EquippedBags)) continue;
                    foreach (var slot in section.Slots)
                    {
                        // Legendary Armory gear a character wears is found in the armory, once.
                        if (slot.IsEmpty || slot.Count == 0 && place.Kind == PlaceKind.Materials || slot.FromArmory) continue;
                        if (Fits(result, slot, query, match)) hits.Add(slot);
                        // The upgrades and infusions in it, each a result of its own.
                        foreach (int inside in slot.UpgradeIds)
                        {
                            var part = new Slot
                            {
                                Place = slot.Place, Section = slot.Section, Index = slot.Index, ItemId = inside, Count = 1,
                                Binding = slot.Binding, BoundTo = slot.BoundTo, Tabs = slot.Tabs, Parent = slot,
                            };
                            if (Fits(result, part, query, match)) hits.Add(part);
                        }
                    }
                }
            }
            return hits;
        }

        /// <summary>The hits under their headings, merged and sorted as the query asks.</summary>
        public static SearchResults Group(CleanupResult result, SearchQuery query, List<Slot> hits)
        {
            var results = new SearchResults { Hits = hits };
            if (result == null) return results;
            if (query.Grouping == SearchGrouping.Merged)
            {
                var group = new SearchGroup { Title = "Everywhere", Slots = Merge(results.Hits, results) };
                results.Groups.Add(group);
            }
            else
            {
                foreach (var byPlace in results.Hits.GroupBy(s => GroupName(s.Place)))
                {
                    var slots = byPlace.ToList();
                    results.Groups.Add(new SearchGroup
                    {
                        Title = byPlace.Key,
                        Slots = query.Grouping == SearchGrouping.ByPlaceMerged ? Merge(slots, results) : slots,
                    });
                }
            }
            foreach (var group in results.Groups)
            {
                group.Total = group.Slots.Sum(s => (long)Math.Max(1, s.Count));
                group.Slots = Sorted(result, group.Slots, query.Sort);
            }
            return results;
        }

        /// <summary>Every searched place, in the game's order, less those the settings leave out.</summary>
        private static IEnumerable<Place> Places(CleanupResult result, SearchOptions options) =>
            result.Account.Everywhere.Where(p =>
                p.Kind == PlaceKind.LegendaryArmory ? options.LegendaryArmory
                : p.Kind == PlaceKind.TradingPostDelivery || p.Kind == PlaceKind.SellOrders || p.Kind == PlaceKind.BuyOrders ? options.TradingPost
                : true);

        /// <summary>The group names the Place filter offers, in the game's order.</summary>
        public static List<string> PlaceNames(CleanupResult result, SearchOptions options) =>
            result == null ? new List<string>() : Places(result, options).Select(GroupName).Distinct().ToList();

        /// <summary>
        /// Whether an item's name (or description) matches the text: every word in it, in any order, or a "quoted
        /// phrase" as written, ignoring case and accents; a number or #number is also its id; a chat code is its item.
        /// </summary>
        public static Func<int, ItemInfo, bool> Matcher(string text, bool descriptions)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return (_, __) => true;

            var codes = ChatCode.Matches(text).Cast<Match>().Select(m => ChatLinkItem(m.Value)).Where(id => id > 0).ToList();
            if (codes.Count > 0) return (id, _) => codes.Contains(id);

            var idMatch = Id.Match(text);
            int wantedId = idMatch.Success && int.TryParse(idMatch.Groups[1].Value, out int parsed) ? parsed : 0;
            bool onlyId = text.StartsWith("#", StringComparison.Ordinal);

            var words = Phrase.Matches(text).Cast<Match>()
                .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
                .Where(w => w.Length > 0).ToList();

            return (id, item) =>
            {
                if (wantedId > 0 && id == wantedId) return true;
                if (onlyId || item == null) return false;
                return words.All(word => Contains(item.Name, word) || descriptions && Contains(item.Description, word));
            };
        }

        private static bool Contains(string text, string word) => text != null && Compare.IndexOf(text, word, Loose) >= 0;

        private static int ChatLinkItem(string code)
        {
            try
            {
                return Gw2ChatLink.TryParse(code, out IGw2ChatLink link) && link is ItemChatLink item ? item.ItemId : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static bool Fits(CleanupResult result, Slot slot, SearchQuery query, Func<int, ItemInfo, bool> match)
        {
            var item = result.Item(slot.ItemId);
            if (!match(slot.ItemId, item)) return false;
            if (query.Type != null && item?.Type != query.Type) return false;
            if (query.Subtype != null && item?.Details?.Type != query.Subtype) return false;
            if (query.Rarity != null && item?.Rarity != query.Rarity) return false;
            if (query.Binding != BindingFilter.Any && BindingOf(slot, item) != query.Binding) return false;
            return true;
        }

        /// <summary>How the item in a slot is bound: by the slot's own binding, else the item's flags.</summary>
        public static BindingFilter BindingOf(Slot slot, ItemInfo item)
        {
            if (slot.Binding == "Character" || item != null && item.HasFlag("SoulbindOnAcquire")) return BindingFilter.Soulbound;
            if (slot.Binding == "Account" || item != null && item.HasFlag("AccountBound")) return BindingFilter.AccountBound;
            return BindingFilter.NotBound;
        }

        /// <summary>One stand-in slot per item, its count the sum; <see cref="SearchResults.Merged"/> keeps what each stands for.</summary>
        private static List<Slot> Merge(List<Slot> slots, SearchResults results)
        {
            var merged = new List<Slot>();
            foreach (var byItem in slots.GroupBy(s => s.ItemId))
            {
                var all = byItem.ToList();
                if (all.Count == 1)
                {
                    merged.Add(all[0]);
                    continue;
                }
                // Equipped only if every one is: a mix stands in from a slot that isn't, and gets no mark.
                var first = all.FirstOrDefault(s => !Advices.IsEquipped(s)) ?? all[0];
                var verdicts = all.Select(Advices.Of).Distinct().Count();
                var stand = new Slot
                {
                    Place = first.Place, Section = first.Section, Index = first.Index, ItemId = first.ItemId,
                    Count = (int)Math.Min(int.MaxValue, all.Sum(s => (long)Math.Max(1, s.Count))),
                    Binding = all.All(s => s.Binding == first.Binding) ? first.Binding : null,
                    Verdict = verdicts == 1 ? first.Verdict : null,
                };
                results.Merged[stand] = all;
                merged.Add(stand);
            }
            return merged;
        }

        private static List<Slot> Sorted(CleanupResult result, List<Slot> slots, SearchSort sort)
        {
            string NameOf(Slot s) => result.Item(s.ItemId)?.Name ?? "";
            int RarityOf(Slot s) => Array.IndexOf(Rarities, result.Item(s.ItemId)?.Rarity);
            switch (sort)
            {
                case SearchSort.Name:
                    return slots.OrderBy(NameOf, StringComparer.CurrentCultureIgnoreCase).ToList();
                case SearchSort.Count:
                    return slots.OrderByDescending(s => s.Count).ThenBy(NameOf, StringComparer.CurrentCultureIgnoreCase).ToList();
                case SearchSort.Rarity:
                    return slots.OrderByDescending(RarityOf).ThenBy(NameOf, StringComparer.CurrentCultureIgnoreCase).ToList();
                case SearchSort.Value:
                    return slots.OrderByDescending(s => (long)UnitValue(result, s) * Math.Max(1, s.Count)).ThenBy(NameOf, StringComparer.CurrentCultureIgnoreCase).ToList();
                default:
                    return slots; // already in the game's order
            }
        }

        /// <summary>One item's worth, in copper: its Trading Post sell listing, else what a merchant pays.</summary>
        public static int UnitValue(CleanupResult result, Slot slot)
        {
            if (result.Prices.TryGetValue(slot.ItemId, out var price) && price.Sell > 0) return price.Sell;
            return result.Item(slot.ItemId)?.VendorValue ?? 0;
        }

        /// <summary>
        /// The types and subtypes of the items the search looks through (not the other items whose details were fetched,
        /// such as refined materials), for the filter dropdowns: type → its subtypes.
        /// </summary>
        public static SortedDictionary<string, SortedSet<string>> Types(CleanupResult result, SearchOptions options)
        {
            var types = new SortedDictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
            if (result == null) return types;
            var ids = new HashSet<int>(Places(result, options).SelectMany(p => p.Slots)
                .Where(s => !s.IsEmpty && !(s.Count == 0 && s.Place.Kind == PlaceKind.Materials))
                .SelectMany(s => new[] { s.ItemId }.Concat(s.UpgradeIds)));
            foreach (var item in ids.Select(result.Item).Where(i => i != null))
            {
                if (string.IsNullOrEmpty(item.Type)) continue;
                if (!types.TryGetValue(item.Type, out var subtypes)) types[item.Type] = subtypes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                string subtype = item.Details?.Type;
                if (!string.IsNullOrEmpty(subtype) && subtype != "Default" && subtype != "None") subtypes.Add(subtype);
            }
            return types;
        }

        /// <summary>"CraftingMaterial" as "Crafting Material".</summary>
        public static string Spaced(string text) =>
            string.IsNullOrEmpty(text) ? "" : string.Concat(text.Select((c, i) => i > 0 && char.IsUpper(c) && !char.IsUpper(text[i - 1]) ? " " + c : c.ToString()));

        public static string Describe(Enum value)
        {
            var field = value.GetType().GetField(value.ToString());
            var description = field?.GetCustomAttributes(typeof(DescriptionAttribute), false).OfType<DescriptionAttribute>().FirstOrDefault();
            return description?.Description ?? value.ToString();
        }

        /// <summary>A count as Item Search shows a merged stack: 12,345 → "12.3K", 1,500,000 → "1.50M"; under 10,000 as it is.</summary>
        public static string Short(long count)
        {
            if (count >= 1_000_000) return (count / 1_000_000d).ToString("0.00", CultureInfo.CurrentCulture) + "M";
            if (count >= 10_000) return (count / 1_000d).ToString("0.0", CultureInfo.CurrentCulture) + "K";
            return count.ToString(CultureInfo.CurrentCulture);
        }
    }
}
