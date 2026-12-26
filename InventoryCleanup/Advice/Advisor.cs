using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Bytex.InventoryCleanup.Data;

namespace Bytex.InventoryCleanup.Advice
{
    /// <summary>The settings the advice follows.</summary>
    internal sealed class AdviceOptions
    {
        /// <summary>Price items at the highest buy order (sold at once) rather than the lowest sell listing.</summary>
        public bool InstantSell;
        /// <summary>Below this (copper, after fees), the Trading Post isn't worth the trouble.</summary>
        public int SellThreshold = 500;
        /// <summary>Upgrades worth this much (copper, after fees) or more are worth taking out first.</summary>
        public int ExtractAbove = 5000;
        /// <summary>Materials a salvage of fine or masterwork gear gives on average.</summary>
        public double SalvageYield = 2;
        /// <summary>Below this (copper, the salvage estimate), salvaging isn't worth the trouble.</summary>
        public int SalvageFrom;
        /// <summary>How many of each material the storage holds; 0 works it out from what's stored.</summary>
        public int MaterialStorageSize;
        /// <summary>Refine a material once there are this many.</summary>
        public int RefineAbove = 250;
        /// <summary>The API's language the items' names and descriptions are in (en, de, fr, es, zh; Korean gets en).</summary>
        public string Language = "en";
    }

    /// <summary>Everything the advice is made from.</summary>
    internal sealed class AdviceInput
    {
        public AccountSnapshot Account;
        public Dictionary<int, ItemInfo> Items;
        public Dictionary<int, Price> Prices;
        public StaticData Static;
        public Dictionary<int, List<RecipeUse>> Recipes;
        public Dictionary<int, WikiItem> Wiki;
        public Func<string, int> WikiPageId;
        /// <summary>What ordinary gear salvages into, from the wiki; null without it.</summary>
        public SalvageRules Salvage;
        /// <summary>The festivals' dates, from the wiki; null without it.</summary>
        public List<Festival> Festivals;
        public Overrides Overrides;
        /// <summary>Advice no API gives (gobblers): the module's built-in list, as the player may have changed it.</summary>
        public AdviceList List = AdviceList.Empty;
        public AdviceOptions Options;
    }

    /// <summary>
    /// Decides what to do with every item the account has, from the data alone: the API's item details and flags,
    /// Trading Post prices, the account's unlocks and collections, material storage, recipes, and the wiki's salvage,
    /// festival and recipe data. Makes each slot's verdict (<see cref="Advise"/>). The first rule that applies decides.
    /// </summary>
    internal sealed class Advisor
    {
        // The Trading Post keeps 15 %: a 5 % listing fee and a 10 % exchange fee, also when selling to a buy order.
        private const double AfterFees = 0.85;
        /// <summary>Glob of Ectoplasm, which rare and exotic gear salvages into.</summary>
        internal const int Ectoplasm = 19721;
        // Rare and exotic gear of level 68 and up gives a Glob of Ectoplasm this often (gw2stacks' figure).
        private const double EctoPerSalvage = 0.875;
        private const int MinEctoLevel = 68;
        // What one use of a salvage kit costs, in copper: a Basic Salvage Kit or Copper-Fed Salvage-o-Matic (about 3c),
        // and for rare and exotic gear that gives ectoplasm, a Mystic Salvage Kit (gw2stacks' figure).
        private const double BasicKitCost = 3, MysticKitCost = 10.496;
        // Magic find from luck stops at 300 %, this much luck (the wiki's Luck page); essences used past it are wasted.
        internal const long LuckCap = 4_295_450;
        // Refining is advised only for a gain of at least this (copper) and this share of the ingredients' worth, a craft.
        private const int MinRefineGain = 100;
        private const double MinRefineGainShare = 0.05;
        // An unopened container that sells for this much (copper, after fees) is sold when what's in it can't be priced.
        private const int UnopenedWorthSelling = 10000;
        // The game's stack size, and the step material storage grows by.
        private const int StackSize = 250;
        // The game's own words for an item kept only for a collection (gw2stacks' Delete rule); English only.
        private const string CollectionOnlyText = "This item only has value as part of a collection.";

        private static readonly Regex Markup = new Regex("<[^>]+>", RegexOptions.Compiled);
        // How many of a container's contents, and of an item's recipe uses, its notes list.
        private const int ContentsShown = 8, UsesShown = 4;

        private readonly AdviceInput _in;
        private readonly AdviceOptions _options;
        private readonly HashSet<int> _materials;
        private readonly Dictionary<int, int> _stored = new Dictionary<int, int>();
        private readonly Dictionary<int, int> _totals = new Dictionary<int, int>();
        private readonly int _storageSize;
        private readonly Dictionary<Slot, Verdict> _verdicts = new Dictionary<Slot, Verdict>();
        // What the account holds anywhere it can use it from: bags, shared slots, bank, storage, worn gear.
        private readonly HashSet<int> _owned;
        // The festivals on today (UTC), whose vendors are named first.
        private readonly List<FestivalVendors> _festivalsOn;

        private Advisor(AdviceInput input)
        {
            _in = input;
            _options = input.Options;
            _owned = new HashSet<int>(input.Account.Places.SelectMany(p => p.Equipment != null ? new[] { p, p.Equipment } : new[] { p })
                .SelectMany(p => p.Slots).Where(s => !s.IsEmpty).Select(s => s.ItemId));
            _materials = new HashSet<int>(input.Static.Materials.SelectMany(c => c.Items ?? new List<int>()));
            _festivalsOn = FestivalVendors.On(DateTime.UtcNow, input.Festivals);

            foreach (var slot in input.Account.MaterialStorage?.Slots ?? Enumerable.Empty<Slot>())
                if (slot.Count > 0) _stored[slot.ItemId] = slot.Count;
            foreach (var slot in input.Account.AllSlots.Where(s => !s.IsEmpty))
                _totals[slot.ItemId] = (_totals.TryGetValue(slot.ItemId, out int t) ? t : 0) + slot.Count;

            // The API doesn't say how many storage upgrades the account has, so the largest stack stored, rounded up to
            // a whole 250, stands in for the size (gw2stacks' rule).
            int largest = _stored.Count == 0 ? 0 : _stored.Values.Max();
            _storageSize = _options.MaterialStorageSize > 0 ? _options.MaterialStorageSize
                : Math.Max(StackSize, (int)Math.Ceiling(largest / (double)StackSize) * StackSize);
        }

        /// <summary>
        /// Every slot's verdict, by slot (none for an empty slot or an item without details). The slots themselves aren't
        /// touched: the caller puts the verdicts in place all at once, so nothing shown ever has half-made advice.
        /// </summary>
        public static Dictionary<Slot, Verdict> Advise(AdviceInput input)
        {
            var advisor = new Advisor(input);
            var verdicts = advisor._verdicts;
            foreach (var slot in input.Account.AllSlots)
            {
                if (slot.IsEmpty || !input.Items.TryGetValue(slot.ItemId, out var item)) continue;
                var verdict = advisor.Decide(item, slot);
                advisor.AddValues(verdict, item, slot);
                advisor.AddNotes(verdict, item, slot);
                verdicts[slot] = verdict;
            }
            advisor.AdviseStacks();
            // A bound item's reason starts with how it's bound, as that limits what can be done with it.
            foreach (var entry in verdicts)
                if (!entry.Value.Chosen && input.Items.TryGetValue(entry.Key.ItemId, out var item)
                    && Bindings.Bound(entry.Key, item) is string bound)
                    entry.Value.Reason = $"{bound.Replace("Bound", "bound")}. {entry.Value.Reason}";
            return verdicts;
        }

        /// <summary>Puts the verdicts in their slots; slots without one get none. On the update thread, for what's shown.</summary>
        public static void Apply(AccountSnapshot account, Dictionary<Slot, Verdict> verdicts)
        {
            foreach (var slot in account.AllSlots)
                slot.Verdict = verdicts.TryGetValue(slot, out var verdict) ? verdict : null;
        }

        // ---- The rules ----

        // How many other pieces of advice a verdict lists under its own.
        private const int MaxAlso = 2;

        private Verdict Decide(ItemInfo item, Slot slot)
        {
            if (_in.Overrides.TryGet(item.Id, out var chosen))
                return new Verdict(chosen, chosen == AdviceKind.Keep ? "You chose to always keep it." : "You chose this advice for it.") { Chosen = true };

            // The built-in list's advice for it (not a gobbler's: those are weighed below with the rest).
            if (_in.List.For(item.Id, item.Name).FirstOrDefault(e => e.Kind != AdviceKind.Gobbler) is AdviceListEntry listed)
                return new Verdict(listed.Kind, listed.Reason);

            // What's in material storage stays there, unless it's better refined.
            if (slot.Place.Kind == PlaceKind.Materials)
                return slot.Count == 0 ? new Verdict(AdviceKind.NoAdvice, "None stored.")
                    : Refine(item) ?? Stored(item, slot);

            // The first rule that applies decides; the next ones that ask for something else are listed under it.
            Verdict main = null;
            foreach (var (rule, alternative) in Rules(item, slot))
            {
                if (main != null && !alternative) continue;
                var verdict = rule();
                if (verdict == null) continue;
                verdict = NeverDeleted(item, verdict);
                if (main == null)
                {
                    main = verdict;
                    continue;
                }
                if (!Advices.IsAction(verdict.Advice) || verdict.Advice == AdviceKind.Delete || verdict.Advice == AdviceKind.Stack
                    || verdict.Advice == main.Advice || main.Also.Any(a => a.Advice == verdict.Advice)) continue;
                // Something to keep is offered only what turns it into more: a sale or an exchange.
                if (main.Advice == AdviceKind.Keep && verdict.Advice != AdviceKind.SellOnTradingPost && verdict.Advice != AdviceKind.Convert
                    && verdict.Advice != AdviceKind.Gobbler) continue;
                main.Collections ??= verdict.Collections;
                main.Also.Add(new Verdict(verdict.Advice, verdict.Reason));
                if (main.Also.Count >= MaxAlso) break;
            }
            // Gear whose skin isn't in the wardrobe: equipping it adds the skin, whatever else is done with it after.
            if (item.IsEquipment && item.DefaultSkin is int skin && Known(AccountUnlocks.Kinds.Skins) && !_in.Account.Unlocks.Skins.Contains(skin)
                && main.Advice != AdviceKind.UseToUnlock && main.Also.All(a => a.Advice != AdviceKind.UseToUnlock))
                main.Also.Insert(0, new Verdict(AdviceKind.UseToUnlock, "Equip it to add its skin to your wardrobe; it becomes bound to you."));
            AddAlternatives(main, item);
            // Delete is advised only when nothing else is: with any other advice, that comes first and Delete goes (only an
            // unlocked skin item, in Unlock, lists it under its Use).
            if (main.Advice == AdviceKind.Delete && main.Also.Count > 0)
            {
                var first = main.Also[0];
                first.Also.AddRange(main.Also.Skip(1));
                first.Notes.AddRange(main.Notes);
                first.Collections ??= main.Collections;
                main = first;
            }
            if (main.Also.Count > MaxAlso) main.Also.RemoveRange(MaxAlso, main.Also.Count - MaxAlso);
            return main;
        }

        /// <summary>
        /// A material in storage that isn't better refined: kept there, where it takes no bag space. A sale worth making
        /// is listed under it.
        /// </summary>
        private Verdict Stored(ItemInfo item, Slot slot)
        {
            var keep = new Verdict(AdviceKind.Keep, "Stored in material storage, where it takes no bag space and is ready for crafting.");
            if (Gobbler(item) is Verdict gobbler) keep.Also.Add(gobbler);
            if (TradingPostSale(item, slot) is Verdict sale) keep.Also.Add(sale);
            return keep;
        }

        /// <summary>
        /// Alternatives no rule gives as its own advice: using up a consumable that's kept or sold, salvaging ascended
        /// gear, and salvaging crafted gear for Research Notes. Added only while there's room under <see cref="MaxAlso"/>.
        /// </summary>
        private void AddAlternatives(Verdict main, ItemInfo item)
        {
            if (main.Chosen) return;
            bool Has(AdviceKind advice) => main.Advice == advice || main.Also.Any(a => a.Advice == advice);

            // A gobbler the account doesn't have that would take it.
            if (!Has(AdviceKind.Gobbler) && main.Also.Count < MaxAlso && GobblerElsewhere(item) is Verdict elsewhere)
                main.Also.Add(elsewhere);

            if (!Has(AdviceKind.Use) && (main.Advice == AdviceKind.Keep || main.Advice == AdviceKind.SellOnTradingPost || main.Advice == AdviceKind.Convert)
                && !WastedLuck(item) && UseVerdict(item) is Verdict use && main.Also.Count < MaxAlso)
                main.Also.Add(use);

            if (main.Advice == AdviceKind.Keep && main.Collections == null && item.IsEquipment && item.Rarity == "Ascended"
                && item.Type != "Back" && CanSalvage(item) && main.Also.Count < MaxAlso)
            {
                // The wiki: an attuned ring gives more Stabilizing Matrices; back items aren't worth salvaging.
                string ring = item.Details?.Type == "Ring" ? " Attune it first: an attuned ring gives more Stabilizing Matrices." : "";
                main.Also.Add(new Verdict(AdviceKind.Salvage, $"Salvage it with an Ascended Salvage Tool if no character needs it.{ring}"));
            }

            if (item.IsEquipment && _in.Wiki.TryGetValue(item.Id, out var wiki) && wiki.SalvageTypes != null && wiki.SalvageTypes.Contains("Research")
                && (main.Advice == AdviceKind.Salvage || main.Advice == AdviceKind.SellOnTradingPost || main.Advice == AdviceKind.Keep)
                && main.Also.Count < MaxAlso)
                main.Also.Add(new Verdict(AdviceKind.Salvage, "Salvage it with a Research Kit for Research Notes; its upgrades are destroyed."));
        }

        /// <summary>
        /// The rules, in the order they decide, each with whether it may be listed under another's advice (not those
        /// whose reason says it's the only thing left to do).
        /// </summary>
        private IEnumerable<(Func<Verdict> rule, bool alternative)> Rules(ItemInfo item, Slot slot)
        {
            yield return (() => Armory(item, slot), true);
            yield return (() => Unlock(item, slot), true);
            yield return (() => Collection(item, slot), true);
            yield return (() => Deposit(item), true);
            yield return (() => Gobbler(item), true);
            yield return (() => KeepByKind(item, slot), false);
            yield return (() => Luck(item), true);
            yield return (() => OpenOrUse(item, slot), true);
            yield return (() => Seasonal(item, slot), false);
            yield return (() => Junk(item), true);
            yield return (() => Extract(item, slot), true);
            yield return (() => Gear(item, slot), true);
            yield return (() => SalvageItem(item, slot), true);
            yield return (() => Refine(item), true);
            yield return (() => TradingPostSale(item, slot), true);
            yield return (() => Convert(item, slot), true);
            yield return (() => VendorOnly(item, slot), false);
            yield return (() => CollectionOnly(item), false);
            // Never listed under another: its reason is only the item's description, which a Use reason already
            // gives and Convert carries.
            yield return (() => PlayToUse(item, slot), false);
            yield return (() => Leftover(item, slot), false);
        }

        /// <summary>
        /// Gem Store and Black Lion items, and those the game warns about before destroying, are never advised for
        /// deleting: kept instead.
        /// </summary>
        private Verdict NeverDeleted(ItemInfo item, Verdict verdict)
        {
            if (verdict.Advice != AdviceKind.Delete) return verdict;
            string why = GemStoreText(item);
            if (why == null) return verdict;
            return new Verdict(AdviceKind.Keep, $"{verdict.Reason} {why}") { Collections = verdict.Collections };
        }

        /// <summary>Why an item is never advised for deleting; null if it may be.</summary>
        private string GemStoreText(ItemInfo item)
        {
            if (_in.Wiki.TryGetValue(item.Id, out var wiki) && wiki.GemStore || (item.Name ?? "").StartsWith("Black Lion", StringComparison.OrdinalIgnoreCase))
                return "It's a Gem Store or Black Lion item, so it's never advised for deleting.";
            if (item.HasFlag("DeleteWarning")) return "The game warns before destroying it, so it's never advised for deleting.";
            return null;
        }

        private Verdict Armory(ItemInfo item, Slot slot)
        {
            if (!_in.Static.ArmoryMax.TryGetValue(item.Id, out int max)) return null;
            if (!_in.Account.HasUnlocks || _in.Account.Unlocks.Failed.Contains(AccountUnlocks.Kinds.Armory))
                return new Verdict(AdviceKind.Keep, "A Legendary Armory item. Allow the unlocks permission to check whether it's in your armory.");
            _in.Account.Unlocks.Armory.TryGetValue(item.Id, out int have);
            if (have < max)
                return new Verdict(AdviceKind.UseToUnlock, $"Add it to your Legendary Armory, which has {have} of the {max} it can hold.");
            return TradingPostSale(item, slot, $"Your Legendary Armory already has all {max} it can hold.")
                   ?? new Verdict(AdviceKind.Keep, $"Your Legendary Armory already has all {max} it can hold.");
        }

        private Verdict Unlock(ItemInfo item, Slot slot)
        {
            var unlocks = _in.Account.Unlocks;
            bool? unlocked = null; // null: it unlocks something, but whether it's unlocked isn't known
            string what = "something";
            var details = item.Details;

            // Skin items are "Transmutation" consumables; others unlock through "Unlock" ones.
            if (item.Type == "Consumable" && (details?.Type == "Unlock" || details?.Skins != null && details.Skins.Count > 0))
            {
                switch (details.UnlockType)
                {
                    case "CraftingRecipe":
                        what = "a crafting recipe";
                        var recipes = new[] { details.RecipeId ?? 0 }.Concat(details.ExtraRecipeIds ?? new List<int>()).Where(r => r > 0).ToList();
                        if (Known(AccountUnlocks.Kinds.Recipes) && recipes.Count > 0) unlocked = recipes.All(unlocks.Recipes.Contains);
                        break;
                    case "Dye":
                        what = "a dye";
                        if (Known(AccountUnlocks.Kinds.Dyes) && details.ColorId is int color) unlocked = unlocks.Dyes.Contains(color);
                        break;
                    default:
                        if (details.Skins != null && details.Skins.Count > 0)
                        {
                            what = details.Skins.Count == 1 ? "a skin" : "skins";
                            if (Known(AccountUnlocks.Kinds.Skins)) unlocked = details.Skins.All(unlocks.Skins.Contains);
                        }
                        else
                        {
                            // Bag slots, bank tabs, shared slots, storage space, story content: always worth using.
                            what = UnlockName(details.UnlockType);
                            if (!_in.Static.Unlocks.ContainsKey(item.Id))
                                return new Verdict(AdviceKind.UseToUnlock, $"Use it to unlock {what}.");
                        }
                        break;
                }
            }
            else if (item.Type == "MiniPet" && details?.MinipetId is int mini)
            {
                what = "a miniature";
                if (Known(AccountUnlocks.Kinds.Minis)) unlocked = unlocks.Minis.Contains(mini);
            }

            if (_in.Static.Unlocks.TryGetValue(item.Id, out var unlock) && unlocked == null)
            {
                (what, unlocked) = unlock.Kind switch
                {
                    UnlockKind.Mini => ("a miniature", Known(AccountUnlocks.Kinds.Minis) ? unlocks.Minis.Contains(unlock.Id) : (bool?)null),
                    UnlockKind.Novelty => ("a novelty", Known(AccountUnlocks.Kinds.Novelties) ? unlocks.Novelties.Contains(unlock.Id) : (bool?)null),
                    UnlockKind.Glider => ("a glider", Known(AccountUnlocks.Kinds.Gliders) ? unlocks.Gliders.Contains(unlock.Id) : (bool?)null),
                    UnlockKind.MailCarrier => ("a mail carrier", Known(AccountUnlocks.Kinds.MailCarriers) ? unlocks.MailCarriers.Contains(unlock.Id) : (bool?)null),
                    UnlockKind.Finisher => ("a finisher", Known(AccountUnlocks.Kinds.Finishers) ? unlocks.Finishers.Contains(unlock.Id) : (bool?)null),
                    UnlockKind.Outfit => ("an outfit", Known(AccountUnlocks.Kinds.Outfits) ? unlocks.Outfits.Contains(unlock.Id) : (bool?)null),
                    _ => (what, unlocked),
                };
            }
            else if (what == "something")
            {
                return null; // not an unlock item
            }

            if (unlocked == null)
            {
                string check = _in.Account.HasUnlocks ? "" : " Allow the unlocks permission to check whether you already have it.";
                return new Verdict(AdviceKind.UseToUnlock, $"Use it to unlock {what}.{check}");
            }
            if (unlocked == false) return new Verdict(AdviceKind.UseToUnlock, $"Use it to unlock {what}: you haven't unlocked it yet.");
            // A collection may still want it, unlocked or not.
            var collection = Collection(item, slot);
            if (collection?.Advice == AdviceKind.AddToCollection) return collection;
            string have = $"You've already unlocked {(what == "skins" ? "these skins" : "this " + what.Substring(what.IndexOf(' ') + 1))}.";
            var disposal = Disposal(item, slot, have);
            if (disposal.Advice != AdviceKind.Delete || !(details?.Skins?.Count > 0)) return disposal;
            // A skin item still puts its look on gear without a transmutation charge, so deleting it is only the other choice.
            var apply = new Verdict(AdviceKind.Use, $"{have} Use it to put the look on gear you're wearing without a transmutation charge.");
            if (GemStoreText(item) == null)
                apply.Also.Add(new Verdict(AdviceKind.Delete, "If you don't want the look on any gear: it can't be sold or salvaged."));
            return apply;
        }

        private bool Known(string kind) => _in.Account.HasUnlocks && !_in.Account.Unlocks.Failed.Contains(kind);

        private static string UnlockName(string unlockType) => unlockType switch
        {
            "BagSlot" => "a bag slot",
            "BankTab" => "a bank tab",
            "SharedSlot" => "a shared inventory slot",
            "CollectibleCapacity" => "more material storage",
            "BuildLibrarySlot" => "a build storage slot",
            "BuildLoadoutTab" => "a build template",
            "GearLoadoutTab" => "an equipment template",
            "Champion" => "a Mist Champion",
            "Content" => "content",
            _ => "something",
        };

        private Verdict Collection(ItemInfo item, Slot slot)
        {
            _in.Static.Collections.TryGetValue(item.Id, out var uses);
            _in.Wiki.TryGetValue(item.Id, out var wiki);
            if ((uses == null || uses.Count == 0) && wiki?.Collections == null) return null;

            if (uses != null && uses.Count > 0 && _in.Account.HasProgression)
            {
                var needed = uses.Where(u => !(_in.Account.Achievements.TryGetValue(u.AchievementId, out var progress)
                                               && (progress.done || progress.bits.Contains(u.Bit)))).ToList();
                if (needed.Count > 0)
                    return new Verdict(AdviceKind.AddToCollection, $"Part of {Names(needed.Select(n => n.Name))}, which you haven't finished.")
                    {
                        Collections = needed.Select(n => n.Name).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList(),
                    };
                // A consumable still does what it did before the collection (a potion, food): the later rules decide.
                if (item.Type == "Consumable" && (item.Details?.Type == "Food" || item.Details?.Type == "Utility"
                                                  || Clean(item.Description) is string does && does.Length > 0 && does != CollectionOnlyText)) return null;
                return Disposal(item, slot, CollectionsDone(uses));
            }

            var names = uses != null && uses.Count > 0 ? uses.Select(u => u.Name) : wiki.Collections;
            string check = _in.Account.HasProgression ? "" : " Allow the progression permission to check whether you still need it.";
            return new Verdict(AdviceKind.Keep, $"Part of {Names(names)}.{check}")
            {
                Collections = names.Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList(),
            };
        }

        /// <summary>
        /// Why no collection needs the item now: each one it's for is either finished, or not finished but already has
        /// this item added, which mustn't read as if the whole collection were done.
        /// </summary>
        private string CollectionsDone(List<CollectionUse> uses)
        {
            bool Finished(CollectionUse u) => _in.Account.Achievements.TryGetValue(u.AchievementId, out var p) && p.done;
            var finished = uses.Where(Finished).Select(u => u.Name).ToList();
            var added = uses.Where(u => !Finished(u)).Select(u => u.Name).Except(finished).ToList();
            if (added.Count == 0) return $"You've finished {Names(finished)}, which it was for.";
            if (finished.Count == 0) return $"You've already added it to {Names(added)}, which is all it was for.";
            return $"You've already added it to {Names(added)} and finished {Names(finished)}, which is all it was for.";
        }

        private Verdict Deposit(ItemInfo item)
        {
            if (!_materials.Contains(item.Id)) return null;
            _stored.TryGetValue(item.Id, out int stored);
            if (stored >= _storageSize) return null; // full: what else to do with it is decided below
            return new Verdict(AdviceKind.Deposit, $"Material storage holds it: {stored:N0} of {_storageSize:N0} there now.");
        }

        private Verdict KeepByKind(ItemInfo item, Slot slot)
        {
            string details = item.Details?.Type;
            if (item.Type == "Bag")
                return SpareBag(item)
                    ? Disposal(item, slot, "Every character already carries bags at least this big, and none has an empty bag slot.")
                    : new Verdict(AdviceKind.Keep, "A bag. Equip it in place of a smaller one, or keep it spare.");
            if (GobblerItself(item) is Verdict gobbler) return gobbler;
            if (item.Type == "Tool" || item.Type == "Gathering")
                return new Verdict(AdviceKind.Keep, item.Type == "Tool" ? "A salvage kit or other tool." : "A gathering tool.");
            // Gizmos that are never used up (a Recharging Teleport to Friend), and keys for chests.
            if (item.Type == "Gizmo" && details == "UnlimitedConsumable")
                return new Verdict(AdviceKind.Keep, "It never runs out: keep it, in a shared slot if you have one free.");
            if (item.Type == "Gizmo" && details == "ContainerKey")
                return new Verdict(AdviceKind.Keep, "A key: keep it for the chests it opens.");
            if (item.Type == "Consumable" && (details == "Food" || details == "Utility") && !IsBooster(item))
                return new Verdict(AdviceKind.Keep, "Food or a utility: use it in play, or keep it for when you need it.");
            bool skins = item.Details?.Skins != null && item.Details.Skins.Count > 0;
            if (item.Type == "Consumable" && (details == "Transmutation" && !skins || details == "UpgradeRemoval" || details == "TeleportToFriend" || details == "AppearanceChange"))
                return new Verdict(AdviceKind.Keep, "A convenience item worth keeping, in a shared slot if you have one free.");
            if (item.IsEquipment && (item.Rarity == "Ascended" || item.Rarity == "Legendary"))
                return new Verdict(AdviceKind.Keep, $"{item.Rarity} gear: keep it for a character who needs it.");
            return null;
        }

        /// <summary>
        /// Whether no character could use this bag: every character's bags loaded, none has an empty bag slot, and each
        /// carries bags of its kind (invisible or not) at least as big. Unknown sizes count as needed.
        /// </summary>
        private bool SpareBag(ItemInfo bag)
        {
            if (!(bag.Details?.Size is int size) || _in.Account.FailedCharacters.Count > 0) return false;
            var characters = _in.Account.Places.Where(p => p.Kind == PlaceKind.Character).ToList();
            if (characters.Count == 0) return false;
            foreach (var character in characters)
            {
                if (character.EmptyBagSlots > 0 || character.Equipment == null) return false;
                var sizes = character.Equipment.Sections.Where(s => s.Title == Section.EquippedBags).SelectMany(s => s.Slots)
                    .Select(s => _in.Items.TryGetValue(s.ItemId, out var info) ? info.Details : null).ToList();
                if (sizes.Any(d => d?.Size == null)) return false;
                var same = sizes.Where(d => d.NoSellOrSort == bag.Details.NoSellOrSort).ToList();
                // No bag of its kind: whether it would take another's place is the player's choice.
                if (same.Count == 0 || same.Min(d => d.Size.Value) < size) return false;
            }
            return true;
        }

        /// <summary>Essences of Luck, by their wiki page's name (the same in every game language): wasted past the cap.</summary>
        private Verdict Luck(ItemInfo item)
        {
            if (!IsEssenceOfLuck(item) || !(_in.Account.Luck is long luck)) return null;
            if (luck >= LuckCap)
                return new Verdict(AdviceKind.Delete, "Your luck is at its cap (300 % magic find), so essences of luck do nothing now.");
            return new Verdict(AdviceKind.Use, $"Use it for luck: {LuckCap - luck:N0} more reaches the cap of 300 % magic find.");
        }

        private bool IsEssenceOfLuck(ItemInfo item) =>
            _in.Wiki.TryGetValue(item.Id, out var wiki) && wiki.Page != null && wiki.Page.EndsWith("Essence of Luck", StringComparison.OrdinalIgnoreCase);

        private static readonly System.Text.RegularExpressions.Regex BoosterWord =
            new System.Text.RegularExpressions.Regex(@"\bBooster\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// A booster (experience, karma, magic find, celebration…). The API has no booster type, so, as with Essences
        /// of Luck, by its wiki page's name, the same in every game language; with no wiki page, by its English name.
        /// </summary>
        private bool IsBooster(ItemInfo item)
        {
            if (item.Type != "Consumable") return false;
            if (_in.Wiki.TryGetValue(item.Id, out var wiki) && wiki.Page != null) return BoosterWord.IsMatch(wiki.Page);
            return _options.Language == "en" && BoosterWord.IsMatch(item.Name ?? "");
        }

        /// <summary>An Essence of Luck while the account's luck is at its cap: using it does nothing.</summary>
        private bool WastedLuck(ItemInfo item) => _in.Account.Luck is long luck && luck >= LuckCap && IsEssenceOfLuck(item);

        private Verdict OpenOrUse(ItemInfo item, Slot slot)
        {
            if (item.Type == "Container") return Container(item, slot);
            if (WastedLuck(item)) return null;
            if (UseVerdict(item) is Verdict use)
            {
                // A booster is always for using; a sale worth making is listed under it.
                if (IsBooster(item)) return use;
                // Something that can be sold, or crafted with, isn't used up first: the rules below weigh that, and Use
                // is listed under them.
                bool unbound = !item.AlwaysBound && slot.Binding == null;
                if (unbound && (UsedInCrafting(item) || Tradeable(item, slot) && TradingPostValue(item.Id) >= _options.SellThreshold)) return null;
                return use;
            }
            return null;
        }

        /// <summary>
        /// A consumable that turns into what it gives (currency, karma, luck, unlocks), or a booster; null if it isn't
        /// one.
        /// </summary>
        private Verdict UseVerdict(ItemInfo item)
        {
            if (item.Type != "Consumable") return null;
            string details = item.Details?.Type;
            if (!(item.HasFlag("BulkConsume") || details == "Currency" || details == "RandomUnlock" || details == "MountRandomUnlock" || IsBooster(item)))
                return null;
            string what = Clean(item.Description);
            if (!string.IsNullOrEmpty(what)) return new Verdict(AdviceKind.Use, $"Use it. {what}");
            return new Verdict(AdviceKind.Use, IsBooster(item) ? "Use it for its boost, which lasts a limited time."
                : details == "Booze" ? "Drink it: it's alcohol, which counts toward drinking achievements."
                : "Use it: it turns into what it gives.");
        }

        /// <summary>
        /// A container: opened, unless it needs a key, or it sells unopened for more than everything in it fetches
        /// (known only when the wiki says it always gives all of it, and each part is traded), or, when that isn't known, for
        /// <see cref="UnopenedWorthSelling"/> or more.
        /// </summary>
        private Verdict Container(ItemInfo item, Slot slot)
        {
            // The game's "OpenUI" containers (Black Lion Chests, say) open only with a key.
            if (item.Details?.Type == "OpenUI")
                return new Verdict(AdviceKind.Keep, "It needs a key to open.");
            const string open = "A container: open it to see what's inside.";
            if (!Tradeable(item, slot) || !(TradingPostValue(item.Id) is int unopened)) return new Verdict(AdviceKind.Open, open);
            // Opening it can't be undone, so one worth a lot is sold rather than opened for something unknown.
            Verdict Unpriced() => unopened >= UnopenedWorthSelling
                ? new Verdict(AdviceKind.SellOnTradingPost, $"Unopened it sells for {Advices.Coins(unopened)} after fees; not everything in it can be priced.")
                {
                    Also = { new Verdict(AdviceKind.Open, "Open it if you want what it may give more than the coin.") },
                }
                : new Verdict(AdviceKind.Open, open);
            if (!_in.Wiki.TryGetValue(item.Id, out var wiki) || wiki.ContentParts == null) return Unpriced();

            var certain = wiki.ContentParts.Where(p => p.Guaranteed).ToList();
            if (certain.Count == 0) return Unpriced();
            int worth = 0;
            bool allPriced = true;
            foreach (var part in certain)
            {
                if (_in.WikiPageId(part.Page) is int id && id > 0 && TradingPostValue(id) is int each) worth += (int)Math.Round(each * part.Quantity);
                else allPriced = false;
            }
            bool everything = allPriced && certain.Count == wiki.ContentParts.Count;
            if (everything && unopened > worth && unopened >= _options.SellThreshold)
                return new Verdict(AdviceKind.SellOnTradingPost,
                    $"Unopened it sells for {Advices.Coins(unopened)} after fees, more than what's in it fetches ({Advices.Coins(worth)}).")
                {
                    Also = { new Verdict(AdviceKind.Open, $"Open it: what's in it fetches {Advices.Coins(worth)}.") },
                };
            if (worth <= 0 || !everything && unopened > worth && unopened >= UnopenedWorthSelling) return Unpriced();
            return new Verdict(AdviceKind.Open, everything
                ? $"What's in it fetches {Advices.Coins(worth)}, more than the {Advices.Coins(unopened)} it sells for unopened."
                : $"What it always gives fetches at least {Advices.Coins(worth)}; unopened it sells for {Advices.Coins(unopened)}.");
        }

        private Verdict Seasonal(ItemInfo item, Slot slot)
        {
            if (!_in.Wiki.TryGetValue(item.Id, out var wiki) || wiki.SeasonalEvent == null) return null;
            if (Tradeable(item, slot)) return null; // its price decides, below
            return new Verdict(AdviceKind.Keep, $"For {wiki.SeasonalEvent}: keep it until the festival comes back.");
        }

        private Verdict Junk(ItemInfo item)
        {
            if (item.Rarity != "Junk" || item.HasFlag("NoSell")) return null;
            // A few event trophies are labelled junk wrongly (the wiki's Junk page): the wiki's uses for it decide.
            if (_in.Wiki.TryGetValue(item.Id, out var wiki)
                && (wiki.UsedIn?.Count > 0 || wiki.ExchangedAt?.Count > 0 || wiki.Collections?.Count > 0)) return null;
            return new Verdict(AdviceKind.SellToVendor, "Junk: sell it to any vendor.");
        }

        private Verdict Extract(ItemInfo item, Slot slot)
        {
            if (!item.IsEquipment) return null;
            var upgrades = slot.UpgradeIds.ToList();
            if (upgrades.Count == 0) return null;
            int value = 0;
            var worth = new List<string>();
            foreach (int id in upgrades)
            {
                int? net = TradingPostValue(id);
                if (net == null) continue;
                value += net.Value;
                if (_in.Items.TryGetValue(id, out var upgrade)) worth.Add(upgrade.Name);
            }
            if (value < _options.ExtractAbove || worth.Count == 0) return null;
            return new Verdict(AdviceKind.ExtractUpgrades,
                $"Its {Names(worth)} sell for {Advices.Coins(value)}: take them out before salvaging or selling it.");
        }

        private Verdict Gear(ItemInfo item, Slot slot)
        {
            if (!item.IsEquipment) return null;
            // An ingredient (a precursor's, an upgraded version's) is kept rather than salvaged: it can't be got back.
            if (UsedInCrafting(item))
                return new Verdict(AdviceKind.Keep, FirstUse(item) is string use
                    ? $"Used to make {use}; salvaging would lose it."
                    : "Used in crafting; salvaging would lose it.");
            return SellOrSalvage(item, slot);
        }

        /// <summary>
        /// A salvage item (scraps, chunks, garments): not gear, but salvaged for materials, which its wiki page lists.
        /// Weighed as gear is.
        /// </summary>
        private Verdict SalvageItem(ItemInfo item, Slot slot) => IsSalvageItem(item) ? SellOrSalvage(item, slot) : null;

        private bool IsSalvageItem(ItemInfo item) =>
            !item.IsEquipment && item.Type != "Container" && CanSalvage(item)
            && _in.Wiki.TryGetValue(item.Id, out var wiki) && wiki.SalvagesInto != null && wiki.SalvagesInto.Count > 0
            && (wiki.SalvageTypes == null || wiki.SalvageTypes.Contains("Standard"));

        /// <summary>The Trading Post, salvaging or a vendor, whichever gives most; else deleted or kept.</summary>
        private Verdict SellOrSalvage(ItemInfo item, Slot slot)
        {
            int? tradingPost = Tradeable(item, slot) ? TradingPostValue(item.Id) : null;
            int? salvage = SalvageEstimate(item);
            bool salvageable = CanSalvage(item);
            int vendor = CanVendor(item) ? item.VendorValue : 0;
            string kit = $" Use {KitFor(item)}.";

            if (tradingPost is int tp && tp >= Math.Max(_options.SellThreshold, vendor + 1) && (!salvageable || tp >= (salvage ?? 0)))
                return new Verdict(AdviceKind.SellOnTradingPost, salvage is int s && salvageable
                    ? $"Sells for {Advices.Coins(tp)} after fees; salvaging gives about {Advices.Coins(s)}."
                    : $"Sells for {Advices.Coins(tp)} after fees.");
            // Why the Trading Post isn't advised though others like it are traded, said first, as its price would
            // otherwise make the advice look wrong: this one's bound, or the price is under Sell on Trading Post From.
            bool cheap = tradingPost is int low && low < _options.SellThreshold;
            string bound = BoundNote(item, slot) ?? (cheap
                ? $"It sells for only {Advices.Coins(tradingPost.Value)} after fees, under Sell on Trading Post From ({Advices.Coins(_options.SellThreshold)})."
                : null);
            // Salvaged unless a vendor pays more than the materials are worth, or they're worth less than Salvage From.
            bool worthSalvaging = !(salvage is int under && under < _options.SalvageFrom);
            if (salvageable && worthSalvaging && !(salvage is int less && less < vendor))
                return new Verdict(AdviceKind.Salvage, Noted(bound, (salvage is int s2
                    ? $"Salvaging gives about {Advices.Coins(s2)} in materials{(!cheap && tradingPost is int tp2 ? $"; it sells for {Advices.Coins(tp2)}" : "")}."
                    : "Salvage it for materials.") + kit));
            if (tradingPost is int tp3 && tp3 > vendor)
                return new Verdict(AdviceKind.SellOnTradingPost, $"Sells for {Advices.Coins(tp3)} after fees.");
            string tooLittle = salvageable && !worthSalvaging
                ? $"Salvaging gives only about {Advices.Coins(salvage.Value)}, under Salvage From ({Advices.Coins(_options.SalvageFrom)})"
                : null;
            if (vendor > 0 && tooLittle != null)
                return new Verdict(AdviceKind.SellToVendor, Noted(bound, $"{tooLittle}; a vendor pays {Advices.Coins(vendor)}."));
            if (tooLittle != null)
                return new Verdict(AdviceKind.Delete, Noted(bound, $"{tooLittle}, and it can't be sold."));
            if (vendor > 0 && salvageable && salvage is int s3)
                return new Verdict(AdviceKind.SellToVendor, Noted(bound, $"A vendor pays {Advices.Coins(vendor)}, more than salvaging gives (about {Advices.Coins(s3)})."));
            if (vendor > 0)
                return new Verdict(AdviceKind.SellToVendor, Noted(bound, $"Can't be salvaged; a vendor pays {Advices.Coins(vendor)}."));
            return new Verdict(AdviceKind.Keep, Noted(bound, "Can't be salvaged or sold."));
        }

        /// <summary>The salvage kit the guides advise for it (the wiki's Salvage kit page, Making Gold guide).</summary>
        private static string KitFor(ItemInfo item)
        {
            if (item.Rarity == "Ascended") return "an Ascended Salvage Tool";
            if (GivesEcto(item)) return "a Master's or Mystic Salvage Kit, or a Silver-Fed Salvage-o-Matic";
            return "a Basic Salvage Kit or a Copper-Fed Salvage-o-Matic";
        }

        /// <summary>Rare and exotic gear of level 68 and up: salvaged for Globs of Ectoplasm.</summary>
        private static bool GivesEcto(ItemInfo item) =>
            item.IsEquipment && (item.Rarity == "Rare" || item.Rarity == "Exotic") && item.Level >= MinEctoLevel;

        /// <summary>What one use of the kit <see cref="KitFor"/> names costs, in copper.</summary>
        private static double KitCost(ItemInfo item) => GivesEcto(item) ? MysticKitCost : BasicKitCost;

        /// <summary>What the wiki's first recipe use makes ("Dawn"); null if it doesn't say.</summary>
        private string FirstUse(ItemInfo item)
        {
            if (!_in.Wiki.TryGetValue(item.Id, out var wiki) || wiki.UsedIn == null || wiki.UsedIn.Count == 0) return null;
            string use = wiki.UsedIn[0];
            int colon = use.IndexOf(": ", StringComparison.Ordinal);
            return colon >= 0 ? use.Substring(colon + 2) : use;
        }

        private Verdict Refine(ItemInfo item)
        {
            if (!_totals.TryGetValue(item.Id, out int total) || total < _options.RefineAbove) return null;
            if (!_in.Recipes.TryGetValue(item.Id, out var recipes)) return null;

            Verdict best = null;
            int bestGain = 0;
            foreach (var recipe in recipes.Where(r => r.IsRefinement && r.OutputItemId > 0))
            {
                int output = (TradingPostValue(recipe.OutputItemId) ?? 0) * Math.Max(1, recipe.OutputItemCount);
                if (output <= 0) continue;
                // An ingredient without a price (not traded) would count as free and make the gain look bigger than it is.
                var ingredients = recipe.Ingredients ?? new List<Ingredient>();
                if (ingredients.Any(i => TradingPostValue(i.Id) == null)) continue;
                int input = ingredients.Sum(i => TradingPostValue(i.Id).Value * i.Count);
                int gain = output - input;
                // A copper or two a craft isn't worth the trip to a crafting station.
                if (gain < Math.Max(MinRefineGain, (int)(input * MinRefineGainShare)) || gain <= bestGain) continue;
                bestGain = gain;
                string name = _in.Items.TryGetValue(recipe.OutputItemId, out var made) ? made.Name : "something";
                best = new Verdict(AdviceKind.Refine, $"Refine it into {name}: each craft gains about {Advices.Coins(gain)}.");
            }
            return best ?? RefineToSaveSpace(item, recipes);
        }

        /// <summary>
        /// For what can't be sold (bound, or not traded) and isn't going into material storage (not a material, or
        /// storage is full of it): a refinement that takes several of it, with every ingredient on hand, saves space.
        /// gw2stacks' "craft stack away".
        /// </summary>
        private Verdict RefineToSaveSpace(ItemInfo item, List<RecipeUse> recipes)
        {
            if (!item.AlwaysBound && TradingPostValue(item.Id) != null) return null;
            if (_materials.Contains(item.Id) && !(_stored.TryGetValue(item.Id, out int stored) && stored >= _storageSize)) return null;
            RecipeUse best = null;
            int bestCount = 1;
            foreach (var recipe in recipes.Where(r => r.IsRefinement && r.OutputItemId > 0 && r.Ingredients != null))
            {
                int count = recipe.Ingredients.Where(i => i.Id == item.Id).Sum(i => i.Count);
                if (count <= bestCount) continue;
                // Every item ingredient on hand (other kinds, coin say, aren't counted).
                if (recipe.Ingredients.Any(i => i.Type != "Currency" && i.Type != "GuildUpgrade" && !(_totals.TryGetValue(i.Id, out int have) && have >= i.Count))) continue;
                best = recipe;
                bestCount = count;
            }
            if (best == null) return null;
            string name = _in.Items.TryGetValue(best.OutputItemId, out var made) ? made.Name : "something";
            return new Verdict(AdviceKind.Refine, $"Refine it into {name} to save space: it can't be sold, and each craft takes {bestCount:N0}.");
        }

        private Verdict TradingPostSale(ItemInfo item, Slot slot, string why = null)
        {
            if (!Tradeable(item, slot)) return null;
            int? tp = TradingPostValue(item.Id);
            int vendor = CanVendor(item) ? item.VendorValue : 0;
            // Being an ingredient somewhere (a Mystic Forge recipe, say) doesn't stop it being worth selling; the
            // tooltip's notes say what it's used in.
            if (tp is int value && value >= Math.Max(_options.SellThreshold, vendor + 1))
                return new Verdict(AdviceKind.SellOnTradingPost, $"{(why == null ? "" : why + " ")}Sells for {Advices.Coins(value)} after fees.");
            return null;
        }

        /// <summary>
        /// A vendor takes it in exchange for something else (a trade contract's vendor, a token's). The item's own
        /// description, which Play to Use would give (often where the vendor is), is added to the reason.
        /// </summary>
        private Verdict Convert(ItemInfo item, Slot slot)
        {
            if (!_in.Wiki.TryGetValue(item.Id, out var wiki) || wiki.ExchangedAt == null || wiki.ExchangedAt.Count == 0) return null;
            var vendors = wiki.ExchangedAt;
            // The wiki lists an item that opens a vendor of its own (a skin selection, a claim ticket, a Skirmish Chest)
            // as its own vendor: it's opened, not taken anywhere.
            if (wiki.Page != null && vendors.Contains(wiki.Page, StringComparer.OrdinalIgnoreCase))
            {
                string does = Clean(item.Description);
                return new Verdict(AdviceKind.Open, string.IsNullOrEmpty(does)
                    ? "Double-click it to choose what it gives."
                    : $"Double-click it to choose what it gives. {does}");
            }
            // A festival's vendor first while it's on, else last: it's there only part of the year.
            vendors = vendors.OrderBy(VendorOrder).ToList();
            var offers = (wiki.Offers ?? new List<VendorOffers>()).OrderBy(o => VendorOrder(o.Vendor))
                .Select(OfferText).Where(t => t != null).ToList();
            string reason = offers.Count > 0
                ? string.Join(" ", offers)
                : $"{Names(vendors)} {(vendors.Count == 1 ? "takes" : "take")} it in exchange for other things.";
            // Vendors the wiki names without an offer's details.
            var unnamed = vendors.Where(v => wiki.Offers == null || wiki.Offers.All(o => o.Vendor != v || o.First.Count == 0)).ToList();
            if (offers.Count > 0 && unnamed.Count > 0) reason += $" {Names(unnamed)} {(unnamed.Count == 1 ? "takes" : "take")} it too.";
            if (PlayText(item, slot) is string description && !reason.Contains(description)) reason += " " + description;
            return new Verdict(AdviceKind.Convert, reason);
        }

        /// <summary>0 for a vendor of a festival that's on, 1 for one there all year, 2 for a festival's that isn't on.</summary>
        private int VendorOrder(string vendor)
        {
            if (_festivalsOn.Any(f => f.Sells(vendor))) return 0;
            return FestivalVendors.Any(vendor) ? 2 : 1;
        }

        /// <summary>
        /// "Ely Scorchfire gives Thermal Emplacement for 1, with 50 Lump of Mistonium and 5 Glob of Ectoplasm." or, for
        /// a vendor with several offers, "Token Trader gives any of 24 things for it, such as A and B."; null without one.
        /// </summary>
        private static string OfferText(VendorOffers vendor)
        {
            if (vendor.First == null || vendor.First.Count == 0) return null;
            string Thing(ExchangeOffer o) => o.GivesCount > 1 ? $"{o.GivesCount:N0} {o.Gives}" : o.Gives;
            if (vendor.Count <= 1)
            {
                var offer = vendor.First[0];
                string with = offer.With == null || offer.With.Count == 0 ? "" : $", with {Names(offer.With)}";
                return $"{vendor.Vendor} gives {Thing(offer)} for {offer.Takes}{with}.";
            }
            return $"{vendor.Vendor} gives any of {vendor.Count:N0} things for it, such as {Names(vendor.First.Take(2).Select(Thing))}.";
        }

        // ---- Gobblers (the built-in advice list) ----

        /// <summary>
        /// Feed to Gobbler, when a gobbler the account has takes the item and there's enough of it (and of anything
        /// else a trade takes) for one trade; null otherwise.
        /// </summary>
        private Verdict Gobbler(ItemInfo item)
        {
            var trades = GobblerTrades(item).Where(e => _owned.Contains(e.Gobbler.Id)).ToList();
            if (trades.Count == 0) return null;
            return new Verdict(AdviceKind.Gobbler, string.Join(" ", ByGobbler(trades).Select(g => TradeText(g, owned: true))));
        }

        /// <summary>The gobblers the account doesn't have that would take it, as advice to list under another.</summary>
        private Verdict GobblerElsewhere(ItemInfo item)
        {
            var trades = GobblerTrades(item).Where(e => !_owned.Contains(e.Gobbler.Id)).ToList();
            if (trades.Count == 0) return null;
            return new Verdict(AdviceKind.Gobbler, string.Join(" ", ByGobbler(trades).Take(2).Select(g => TradeText(g, owned: false))));
        }

        /// <summary>The list's gobbler trades for the item that the account has enough for.</summary>
        private IEnumerable<AdviceListEntry> GobblerTrades(ItemInfo item) =>
            _in.List.For(item.Id, item.Name).Where(e => e.Kind == AdviceKind.Gobbler
                && Have(item.Id) >= e.Gobbler.Takes
                && (e.Gobbler.With == null || e.Gobbler.With.All(w => Have(w.Id) >= w.Count)));

        private int Have(int id) => _totals.TryGetValue(id, out int n) ? n : 0;

        /// <summary>The trades by gobbler, those with the most trades a day (no limit first) first.</summary>
        private static IEnumerable<List<AdviceListEntry>> ByGobbler(List<AdviceListEntry> trades) =>
            trades.GroupBy(e => e.Gobbler.Id).Select(g => g.ToList())
                .OrderByDescending(g => g[0].Gobbler.DailyTrades ?? int.MaxValue);

        /// <summary>
        /// "Feed 50 to your Mawdrey II for a Gift from Mawdrey II, up to 5 times a day." (owned) or "A Mawdrey II, which
        /// you don't have, takes 50 a day for …"; trades that take something else with it are joined with "or".
        /// </summary>
        private string TradeText(List<AdviceListEntry> trades, bool owned)
        {
            var first = trades[0].Gobbler;
            string name = NameOf(first.Id, first.Name);
            var withs = trades.Select(t => t.Gobbler.With == null || t.Gobbler.With.Count == 0 ? null
                    : Names(t.Gobbler.With.Select(w => $"{w.Count:N0} {NameOf(w.Id, w.Item)}")))
                .Where(w => w != null).Distinct().ToList();
            string with = withs.Count == 0 ? "" : $" with {string.Join(" or ", withs)}";
            string gives = string.IsNullOrWhiteSpace(first.Gives) ? "" : $" for {first.Gives}";
            string daily = first.DailyTrades switch
            {
                null => "",
                1 => ", once a day",
                int n => $", up to {n} times a day",
            };
            return owned
                ? $"Feed {first.Takes:N0}{with} to your {name}{gives}{daily}."
                : $"A {name} (you don't have one) takes {first.Takes:N0}{with}{gives}{daily}.";
        }

        /// <summary>For a gobbler itself: kept, saying what it takes; null for anything else.</summary>
        private Verdict GobblerItself(ItemInfo item)
        {
            var trades = _in.List.TradesOf(item.Id);
            if (trades.Count == 0) return null;
            var takes = trades.Select(t => $"{t.Gobbler.Takes:N0} {NameOf(t.Id ?? 0, t.Item)}").Distinct().ToList();
            string gives = trades[0].Gobbler.Gives;
            return new Verdict(AdviceKind.Keep,
                $"A gobbler: it takes {string.Join(" or ", takes)}{(string.IsNullOrWhiteSpace(gives) ? "" : $" for {gives}")}.");
        }

        private Verdict VendorOnly(ItemInfo item, Slot slot)
        {
            if (!CanVendor(item) || item.VendorValue <= 0 || Tradeable(item, slot)) return null;
            if (UsedInCrafting(item) || _in.Wiki.TryGetValue(item.Id, out var wiki) && wiki.SeasonalEvent != null) return null;
            if (!item.AlwaysBound && slot.Binding == null) return null; // tradeable but unpriced: leave it
            // Account-bound items with a vendor price and no other use the data knows of. A description says what it's for
            // (a consumable's buff, say), which Play to Use gives.
            if (!string.IsNullOrEmpty(Clean(item.Description)) && (item.Type == "Trophy" || item.Type == "Gizmo" || item.Type == "Consumable")) return null;
            return new Verdict(AdviceKind.SellToVendor, Noted(BoundNote(item, slot), $"Its only use is selling it to a vendor, for {Advices.Coins(item.VendorValue)}."));
        }

        private Verdict CollectionOnly(ItemInfo item)
        {
            if (_options.Language != "en" || Clean(item.Description) != CollectionOnlyText) return null;
            return new Verdict(AdviceKind.Delete, "It was only for a collection, and no collection needs it now.");
        }

        private Verdict PlayToUse(ItemInfo item, Slot slot) =>
            PlayText(item, slot) is string description ? new Verdict(AdviceKind.PlayToUse, description) : null;

        /// <summary>
        /// For a bound trophy, gizmo or consumable used in play, its description, which says how; null for anything
        /// else.
        /// </summary>
        private string PlayText(ItemInfo item, Slot slot)
        {
            if (Tradeable(item, slot) || UsedInCrafting(item)) return null;
            if (item.Type != "Trophy" && item.Type != "Gizmo" && item.Type != "Consumable") return null;
            string description = Clean(item.Description);
            return string.IsNullOrEmpty(description) ? null : description;
        }

        /// <summary>
        /// When no rule applies: kept if it's used in crafting (with its sale listed under it); else whatever still brings
        /// something, even under Sell on Trading Post From: the Trading Post, a vendor (using a consumable listed under them),
        /// using it up; else kept.
        /// </summary>
        private Verdict Leftover(ItemInfo item, Slot slot)
        {
            int vendor = CanVendor(item) ? item.VendorValue : 0;
            int? tradingPost = Tradeable(item, slot) ? TradingPostValue(item.Id) : null;
            if (UsedInCrafting(item))
            {
                var keep = new Verdict(AdviceKind.Keep, "Used in crafting.");
                if (tradingPost is int each && each > vendor)
                    keep.Also.Add(new Verdict(AdviceKind.SellOnTradingPost, $"If you won't craft with it: it sells for {Advices.Coins(each)} after fees."));
                return keep;
            }
            // A consumable (a tonic, say) can also just be used.
            string does = item.Type == "Consumable" ? Clean(item.Description) : null;
            var use = string.IsNullOrEmpty(does) ? new Verdict[0] : new[] { new Verdict(AdviceKind.Use, $"Use it. {does}") };
            string unused = use.Length > 0 ? "" : "Nothing else uses it. ";
            if (tradingPost is int value && value > vendor)
                return new Verdict(AdviceKind.SellOnTradingPost,
                    $"{unused}It sells for only {Advices.Coins(value)} after fees, under Sell on Trading Post From ({Advices.Coins(_options.SellThreshold)}), but that's the most it brings.") { Also = use.ToList() };
            if (vendor > 0)
                return new Verdict(AdviceKind.SellToVendor, Noted(BoundNote(item, slot), $"{unused}A vendor pays {Advices.Coins(vendor)}.")) { Also = use.ToList() };
            if (item.Type == "Consumable")
                return new Verdict(AdviceKind.Use, "Double-click it to use it up: the data doesn't say what else it's for.");
            return new Verdict(AdviceKind.Keep, "Nothing in the data says what it's for, so keep it for now: Open Wiki, in its menu, says more.");
        }

        /// <summary>
        /// For an item no longer needed: sell it on the Trading Post if it's worth it, else to a vendor, else salvage
        /// it, else delete it.
        /// </summary>
        private Verdict Disposal(ItemInfo item, Slot slot, string why)
        {
            if (GobblerItself(item) is Verdict gobbler) return new Verdict(AdviceKind.Keep, $"{why} {gobbler.Reason}");
            var sale = TradingPostSale(item, slot, why);
            if (sale != null) return sale;
            // Still useful for crafting, whatever it was for: never a vendor's or the bin's.
            if (_materials.Contains(item.Id))
                return Deposit(item) is Verdict deposit
                    ? new Verdict(AdviceKind.Deposit, $"{why} {deposit.Reason}")
                    : new Verdict(AdviceKind.Keep, $"{why} It's a crafting material, and material storage is full of it.");
            if (UsedInCrafting(item)) return new Verdict(AdviceKind.Keep, $"{why} It's still used in crafting.");
            int vendor = CanVendor(item) ? item.VendorValue : 0;
            string bound = BoundNote(item, slot);
            if (bound != null) why += " " + bound;
            if (vendor > 0) return new Verdict(AdviceKind.SellToVendor, $"{why} A vendor pays {Advices.Coins(vendor)}.");
            if ((item.IsEquipment && CanSalvage(item) || IsSalvageItem(item)) && !(SalvageEstimate(item) is int under && under < _options.SalvageFrom))
                return new Verdict(AdviceKind.Salvage, $"{why} Salvage it for materials with {KitFor(item)}.");
            if (_in.Wiki.TryGetValue(item.Id, out var wiki) && wiki.Historical)
                return new Verdict(AdviceKind.Keep, $"{why} It can't be got again, though, so keep it if you like it.");
            // A gizmo may still work after its collection (a teleport, a pass): a vendor that takes it decides, else what
            // it does is the player's to weigh.
            if (item.Type == "Gizmo" && Clean(item.Description) is string does && does.Length > 0)
                return Convert(item, slot) is Verdict convert && convert.Advice == AdviceKind.Convert
                    ? new Verdict(AdviceKind.Convert, $"{why} {convert.Reason}")
                    : new Verdict(AdviceKind.Keep, $"{why} It may still be useful in play, though: {does}");
            // Worth less than Sell on Trading Post From, but it can be sold.
            if (Tradeable(item, slot) && TradingPostValue(item.Id) is int little && little > 0)
                return new Verdict(AdviceKind.SellOnTradingPost, $"{why} It sells for only {Advices.Coins(little)} after fees, but nothing else brings anything for it.");
            return new Verdict(AdviceKind.Delete, $"{why} It can't be sold or salvaged.");
        }

        // ---- Facts about an item ----

        private static bool CanVendor(ItemInfo item) => !item.HasFlag("NoSell");

        private bool CanSalvage(ItemInfo item) =>
            !item.HasFlag("NoSalvage") && !(_in.Wiki.TryGetValue(item.Id, out var wiki) && wiki.SalvageType == "None");

        private bool Tradeable(ItemInfo item, Slot slot) =>
            !item.AlwaysBound && slot.Binding == null && _in.Prices.ContainsKey(item.Id);

        /// <summary>
        /// For a bound item whose unbound copies are traded: "It can't go on the Trading Post, where unbound ones sell
        /// for 1g after fees." (the reason already starts with how it's bound). Null otherwise.
        /// </summary>
        private string BoundNote(ItemInfo item, Slot slot)
        {
            if (Tradeable(item, slot) || !(Bindings.Bound(slot, item) is string bound)) return null;
            if (!(TradingPostValue(item.Id) is int value)) return null;
            return $"It can't go on the Trading Post, where unbound ones sell for {Advices.Coins(value)} after fees.";
        }

        private static string Noted(string note, string reason) => note == null ? reason : note + " " + reason;

        private bool UsedInCrafting(ItemInfo item) =>
            _in.Recipes.TryGetValue(item.Id, out var recipes) && recipes.Count > 0
            || _in.Wiki.TryGetValue(item.Id, out var wiki) && wiki.UsedIn != null && wiki.UsedIn.Count > 0;

        /// <summary>What one sells for after the Trading Post's fees, at the chosen price; null if it isn't traded.</summary>
        private int? TradingPostValue(int id)
        {
            if (!_in.Prices.TryGetValue(id, out var price)) return null;
            // Selling at once needs a buy order (with none, it can't be sold at once: no value); listing it needs someone
            // else's listing to undercut, else the best buy order is the floor.
            int unit = _options.InstantSell ? price.Buy : (price.Sell > 0 ? price.Sell : price.Buy);
            if (unit <= 0) return null;
            return (int)Math.Floor(unit * AfterFees);
        }

        /// <summary>
        /// What salvaging one gives, roughly: for rare and exotic gear of level 68 and up, its ectoplasm (gw2stacks'
        /// reckoning); for others, the materials it gives (see <see cref="SalvageMaterials"/>) at their Trading Post
        /// value times Salvage Yield.
        /// </summary>
        private int? SalvageEstimate(ItemInfo item) => SalvageEstimate(item, null);

        /// <param name="parts">Filled with what the estimate counts, each material's share, and what else it can give.</param>
        private int? SalvageEstimate(ItemInfo item, List<SalvagePart> parts)
        {
            if (!CanSalvage(item)) return null;
            var materials = SalvageMaterials(item);
            if (GivesEcto(item) && TradingPostValue(Ectoplasm) is int ecto)
            {
                if (parts != null)
                {
                    parts.Add(new SalvagePart { ItemId = Ectoplasm, Name = NameOf(Ectoplasm, "Glob of Ectoplasm"), Amount = EctoPerSalvage, Each = ecto });
                    // Exotics also give Globs of Dark Matter (the wiki: about one in two with a Master's kit), which are
                    // account bound, so not counted.
                    if (item.Rarity == "Exotic")
                    {
                        int darkMatter = _in.WikiPageId(WikiData.DarkMatterPage);
                        parts.Add(new SalvagePart { ItemId = darkMatter, Name = NameOf(darkMatter, WikiData.DarkMatterPage) });
                    }
                    // The rest of what it gives isn't counted: next to the ectoplasm it's worth little.
                    foreach (var (id, page) in materials.Where(m => m.id != Ectoplasm))
                        parts.Add(new SalvagePart { ItemId = id, Name = NameOf(id, page) });
                }
                return Math.Max(0, (int)Math.Round(ecto * EctoPerSalvage - KitCost(item)));
            }

            var priced = new List<(int id, string page, int each)>();
            var unpriced = new List<(int id, string page)>();
            foreach (var (id, page) in materials)
            {
                if (id > 0 && TradingPostValue(id) is int each) priced.Add((id, page, each));
                else unpriced.Add((id, page));
            }
            if (priced.Count == 0) return null;
            // One of the materials, Salvage Yield times: each listed one's share of that on average.
            double share = _options.SalvageYield / priced.Count;
            if (parts != null)
            {
                foreach (var (id, page, each) in priced) parts.Add(new SalvagePart { ItemId = id, Name = NameOf(id, page), Amount = share, Each = each });
                foreach (var (id, page) in unpriced) parts.Add(new SalvagePart { ItemId = id, Name = NameOf(id, page) });
            }
            return Math.Max(0, (int)Math.Round(priced.Average(p => p.each) * _options.SalvageYield - KitCost(item)));
        }

        /// <summary>
        /// The materials salvaging the item can give: those its wiki page lists; else, as most gear pages don't say,
        /// those whose own pages say they're salvaged from gear of its kind and level (<see cref="SalvageRules"/>).
        /// Game id 0 where the wiki didn't give one.
        /// </summary>
        private List<(int id, string page)> SalvageMaterials(ItemInfo item)
        {
            if (_in.Wiki.TryGetValue(item.Id, out var wiki) && wiki.SalvagesInto != null && wiki.SalvagesInto.Count > 0)
                return wiki.SalvagesInto.Select(page => (_in.WikiPageId(page), page)).ToList();
            var rules = _in.Salvage;
            if (rules == null) return new List<(int, string)>();

            string kind = item.Type switch
            {
                "Weapon" => "weapon",
                "Back" => "back item",
                "Trinket" => "trinket",
                "Armor" => item.Details?.WeightClass switch
                {
                    "Light" => "light armor",
                    "Medium" => "medium armor",
                    "Heavy" => "heavy armor",
                    _ => null,
                },
                _ => null,
            };
            if (kind == null) return new List<(int, string)>();
            List<SalvageRule> Matching(string k) => rules.Materials.Where(r => r.Kinds.Contains(k) && item.Level >= r.MinLevel && item.Level <= r.MaxLevel).ToList();
            var found = Matching(kind);
            // Back items give leather as medium armor does (the wiki's Salvage page); the leathers' pages name them only
            // at the top levels.
            if (found.Count == 0 && kind == "back item") found = Matching("medium armor");
            if (kind == "weapon")
            {
                // Logs, ore or either, by weapon type (the Salvage page); a type it doesn't list may give either.
                string type = (item.Details?.Type ?? "").ToLowerInvariant();
                if (!rules.Weapons.TryGetValue(type, out string gives) && WeaponAliases.TryGetValue(type, out string alias)) rules.Weapons.TryGetValue(alias, out gives);
                if (gives == "log") found = found.Where(r => r.Page.EndsWith(" Log", StringComparison.OrdinalIgnoreCase)).ToList();
                else if (gives == "ore") found = found.Where(r => r.Page.EndsWith(" Ore", StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return found.GroupBy(r => r.Id).Select(g => (g.Key, g.First().Page)).ToList();
        }

        // The API's weapon types the wiki names otherwise.
        private static readonly Dictionary<string, string> WeaponAliases = new Dictionary<string, string>
        {
            ["speargun"] = "harpoongun",
            ["harpoon"] = "spear",
        };

        /// <summary>An item's name in the chosen language if its details are loaded, else its wiki page's (English).</summary>
        private string NameOf(int id, string fallback) =>
            id > 0 && _in.Items.TryGetValue(id, out var info) && !string.IsNullOrEmpty(info.Name) ? info.Name : fallback;

        private void AddValues(Verdict verdict, ItemInfo item, Slot slot)
        {
            verdict.Vendor = CanVendor(item) && item.VendorValue > 0 ? item.VendorValue : (int?)null;
            bool tradeable = Tradeable(item, slot);
            verdict.TradingPost = tradeable ? TradingPostValue(item.Id) : null;
            _in.Prices.TryGetValue(item.Id, out var price);
            verdict.TradingPostSell = tradeable && price != null && price.Sell > 0 ? price.Sell : (int?)null;
            verdict.TradingPostBuy = tradeable && price != null && price.Buy > 0 ? price.Buy : (int?)null;
            verdict.SalvageParts = null;
            if (item.IsEquipment || IsSalvageItem(item))
            {
                var parts = new List<SalvagePart>();
                verdict.SalvageEstimate = SalvageEstimate(item, parts);
                if (verdict.SalvageEstimate != null && parts.Count > 0) verdict.SalvageParts = parts;
            }
            else verdict.SalvageEstimate = null;
        }

        private void AddNotes(Verdict verdict, ItemInfo item, Slot slot)
        {
            _in.Wiki.TryGetValue(item.Id, out var wiki);
            if (wiki?.Contents != null && wiki.Contents.Count > 0)
                verdict.Notes.Add("Contains: " + string.Join(", ", wiki.Contents.Take(ContentsShown)) + (wiki.Contents.Count > ContentsShown ? ", …" : ""));
            if (wiki?.UsedIn != null && wiki.UsedIn.Count > 0)
                verdict.Notes.Add("Used in: " + string.Join(", ", wiki.UsedIn.Take(UsesShown)) + (wiki.UsedIn.Count > UsesShown ? ", …" : ""));
            else if (_in.Recipes.TryGetValue(item.Id, out var recipes) && recipes.Count > 0)
                verdict.Notes.Add($"Used in {recipes.Count} crafting {(recipes.Count == 1 ? "recipe" : "recipes")}.");
            if (wiki?.SeasonalEvent != null && verdict.Advice != AdviceKind.Keep) verdict.Notes.Add($"For {wiki.SeasonalEvent}.");
            if (wiki?.Historical == true) verdict.Notes.Add("It can't be got any more.");
            if (item.IsEquipment && item.DefaultSkin is int skin && _in.Account.HasUnlocks && !_in.Account.Unlocks.Skins.Contains(skin)
                && verdict.Advice != AdviceKind.Salvage)
                verdict.Notes.Add("Its skin isn't in your wardrobe yet: salvaging or equipping it would unlock it; selling doesn't.");
            if (_materials.Contains(item.Id) && slot.Place.Kind != PlaceKind.Materials && verdict.Advice != AdviceKind.Deposit
                && _stored.TryGetValue(item.Id, out int stored) && stored >= _storageSize)
                verdict.Notes.Add("Material storage is full of it.");
            if (_options.InstantSell && _in.Prices.TryGetValue(item.Id, out var price) && price.Buy == 0 && price.Sell > 0)
                verdict.Notes.Add($"No buy orders right now; listed, it would sell for {Advices.Coins((int)Math.Floor(price.Sell * AfterFees))} after fees.");
        }

        // ---- Stacks spread over several places ----

        /// <summary>
        /// Items kept in several part stacks (across characters, shared slots and the bank) are marked Stack, all but the
        /// biggest, when putting them together would free slots.
        /// </summary>
        private void AdviseStacks()
        {
            var groups = _in.Account.AllSlots
                .Where(s => !s.IsEmpty && s.Place.Kind != PlaceKind.Materials && _verdicts.TryGetValue(s, out var v) && !v.Chosen
                            && (v.Advice == AdviceKind.Keep || v.Advice == AdviceKind.NoAdvice || v.Advice == AdviceKind.PlayToUse))
                .Where(s => _in.Items.TryGetValue(s.ItemId, out var item) && Stackable(item))
                // Bound to a character, it can't move to another.
                .GroupBy(s => (s.ItemId, s.Binding == "Character" ? s.BoundTo : null));

            foreach (var group in groups)
            {
                var slots = group.ToList();
                int total = slots.Sum(s => s.Count);
                int needed = (int)Math.Ceiling(total / (double)StackSize);
                var partial = slots.Where(s => s.Count < StackSize).OrderByDescending(s => s.Count).ToList();
                if (slots.Count <= needed || partial.Count < 2) continue;

                var keeper = partial[0];
                foreach (var slot in partial.Skip(1))
                {
                    string places = string.Join(", ", partial.Select(s => s.Place.Name).Distinct());
                    var was = _verdicts[slot];
                    _verdicts[slot] = new Verdict(AdviceKind.Stack,
                        $"{slots.Count} stacks of it ({total:N0} in all) in {places}: put them together with the {keeper.Count} in {keeper.Place.Name} to free {slots.Count - needed} {(slots.Count - needed == 1 ? "slot" : "slots")}.")
                    {
                        Vendor = was.Vendor,
                        TradingPost = was.TradingPost,
                        TradingPostSell = was.TradingPostSell,
                        TradingPostBuy = was.TradingPostBuy,
                        SalvageEstimate = was.SalvageEstimate,
                        SalvageParts = was.SalvageParts,
                        Notes = was.Notes,
                        Collections = was.Collections,
                        // What it was advised before still applies, to the stack put together.
                        Also = (Advices.IsAction(was.Advice) ? new[] { new Verdict(was.Advice, was.Reason) } : new Verdict[0])
                            .Concat(was.Also).Take(MaxAlso).ToList(),
                    };
                }
            }
        }

        private static bool Stackable(ItemInfo item) =>
            !item.IsEquipment && item.Type != "Bag" && item.Type != "Tool" && item.Type != "Gathering"
            && !item.HasFlag("Unique");

        // ---- Text ----

        /// <summary>A description without the game's markup (colour tags, line breaks).</summary>
        private static string Clean(string text) =>
            string.IsNullOrEmpty(text) ? text : Markup.Replace(text.Replace("<br>", " "), "").Replace("\n", " ").Trim();

        /// <summary>"A", "A and B", "A, B and C".</summary>
        private static string Names(IEnumerable<string> names)
        {
            var list = names.Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
            if (list.Count == 0) return "a collection";
            if (list.Count == 1) return list[0];
            if (list.Count > 3) return $"{list[0]}, {list[1]} and {list.Count - 2} more";
            return string.Join(", ", list.Take(list.Count - 1)) + " and " + list.Last();
        }
    }
}
