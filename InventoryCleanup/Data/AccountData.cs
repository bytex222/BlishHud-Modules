using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blish_HUD;
using Blish_HUD.Modules.Managers;
using Gw2Sharp;
using Gw2Sharp.WebApi.V2.Models;

namespace Bytex.InventoryCleanup.Data
{
    /// <summary>
    /// The account's own data, through the API key Blish HUD gives the module: every slot of every character's bags,
    /// the shared slots, the bank and the material storage, keeping each slot's place; and, when the key allows, what
    /// the account has unlocked and which collections it has finished.
    /// </summary>
    internal sealed class AccountData
    {
        private static readonly Logger Logger = Logger.GetLogger<AccountData>();

        public static readonly TokenPermission[] Needed = { TokenPermission.Account, TokenPermission.Characters, TokenPermission.Inventories };

        private readonly Gw2ApiManager _api;

        public AccountData(Gw2ApiManager api) => _api = api;

        public bool CanRead => _api.HasPermissions(Needed);
        public bool CanReadUnlocks => _api.HasPermissions(new[] { TokenPermission.Account, TokenPermission.Unlocks });
        public bool CanReadProgression => _api.HasPermissions(new[] { TokenPermission.Account, TokenPermission.Progression });

        /// <summary>Every place the account keeps items, characters first (in the API's order), then shared slots, bank and material storage.</summary>
        public async Task<AccountSnapshot> LoadAsync(List<MaterialCategory> categories, CancellationToken ct)
        {
            var client = _api.Gw2ApiClient.V2;
            var snapshot = new AccountSnapshot { LoadedUtc = DateTime.UtcNow };
            try
            {
                snapshot.AccountName = (await client.Account.GetAsync(ct)).Name;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                Logger.Warn(ex, "Couldn't read the account's name.");
            }

            var names = await client.Characters.IdsAsync(ct);
            var characters = await Task.WhenAll(names.Select(name => LoadCharacterAsync(name, ct)));
            snapshot.Places.AddRange(characters.Where(c => c != null));

            var shared = new Place { Kind = PlaceKind.SharedSlots, Name = "Shared Slots" };
            AddSection(shared, "Shared Slots", 0, await client.Account.Inventory.GetAsync(ct));
            snapshot.Places.Add(shared);

            var bank = new Place { Kind = PlaceKind.Bank, Name = "Bank" };
            var bankSlots = (await client.Account.Bank.GetAsync(ct)).ToList();
            for (int tab = 0; tab * 30 < bankSlots.Count; tab++)
                AddSection(bank, $"Tab {tab + 1}", 0, bankSlots.Skip(tab * 30).Take(30));
            snapshot.Places.Add(bank);

            snapshot.Places.Add(MaterialStorage(await client.Account.Materials.GetAsync(ct), categories));

            if (CanReadUnlocks)
            {
                await LoadUnlocksAsync(snapshot, ct);
                if (snapshot.Unlocks.Armory.Count > 0) snapshot.Extra.Add(Simple(PlaceKind.LegendaryArmory, "Legendary Armory",
                    snapshot.Unlocks.Armory.Select(a => (a.Key, a.Value, (int?)null))));
            }
            if (CanReadProgression)
            {
                foreach (var achievement in await client.Account.Achievements.GetAsync(ct))
                    snapshot.Achievements[achievement.Id] = (achievement.Done, new HashSet<int>(achievement.Bits ?? Enumerable.Empty<int>()));
                snapshot.HasProgression = true;
            }
            if (CanReadTradingPost) await LoadTradingPostAsync(snapshot, ct);
            return snapshot;
        }

        public bool CanReadTradingPost => _api.HasPermissions(new[] { TokenPermission.Account, TokenPermission.Tradingpost });

        /// <summary>The Trading Post's delivery box, sell orders and buy orders; each that fails is left out.</summary>
        private async Task LoadTradingPostAsync(AccountSnapshot snapshot, CancellationToken ct)
        {
            var commerce = _api.Gw2ApiClient.V2.Commerce;
            try
            {
                var delivery = await commerce.Delivery.GetAsync(ct);
                snapshot.DeliveryCoins = delivery.Coins;
                snapshot.Extra.Add(Simple(PlaceKind.TradingPostDelivery, "Delivery Box",
                    (delivery.Items ?? new List<CommerceDeliveryItem>()).Select(i => (i.Id, i.Count, (int?)null))));
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                Logger.Warn(ex, "Couldn't read the Trading Post's delivery box.");
            }
            snapshot.HasTradingPost = true;

            async Task Orders(PlaceKind kind, string name, Func<int, Task<IEnumerable<CommerceTransactionCurrent>>> page)
            {
                var orders = new List<CommerceTransactionCurrent>();
                try
                {
                    // 200 orders a page; a page past the last one fails, so a full page may be the last.
                    for (int number = 0; number < 20; number++)
                    {
                        List<CommerceTransactionCurrent> got;
                        try { got = (await page(number)).ToList(); }
                        catch (Exception) when (number > 0 && !ct.IsCancellationRequested) { break; }
                        orders.AddRange(got);
                        if (got.Count < 200) break;
                    }
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    Logger.Warn(ex, $"Couldn't read the Trading Post's {name.ToLowerInvariant()}.");
                    return;
                }
                snapshot.Extra.Add(Simple(kind, name, orders.Select(o => (o.ItemId, o.Quantity, (int?)o.Price))));
            }
            var current = commerce.Transactions.Current;
            await Orders(PlaceKind.SellOrders, "Sell Orders", async n => await current.Sells.PageAsync(n, 200, ct));
            await Orders(PlaceKind.BuyOrders, "Buy Orders", async n => await current.Buys.PageAsync(n, 200, ct));
        }

        /// <summary>A searched-only place of one section: items with counts and, for orders, prices.</summary>
        private static Place Simple(PlaceKind kind, string name, IEnumerable<(int id, int count, int? price)> items)
        {
            var place = new Place { Kind = kind, Name = name };
            var section = new Section { Place = place, Title = name };
            int index = 0;
            foreach (var (id, count, price) in items)
                if (id > 0) section.Slots.Add(new Slot { Place = place, Section = section, Index = index++, ItemId = id, Count = count, Price = price });
            place.Sections.Add(section);
            return place;
        }

        /// <summary>One character's bags again, for Display in Inventory after the player moved things; null if it failed.</summary>
        public Task<Place> LoadCharacterAsync(string name, CancellationToken ct) => LoadCharacterAsync(name, ct, logFailure: true);

        /// <summary>
        /// A character's bags as a place, with what it has equipped as its <see cref="Place.Equipment"/>: the whole
        /// character in one request, which also gives its profession.
        /// </summary>
        private async Task<Place> LoadCharacterAsync(string name, CancellationToken ct, bool logFailure)
        {
            var client = _api.Gw2ApiClient.V2;
            try
            {
                var character = await client.Characters[name].GetAsync(ct);
                var place = new Place { Kind = PlaceKind.Character, Name = name, Profession = character.Profession };
                var equipment = new Place { Kind = PlaceKind.Equipment, Name = name, Profession = character.Profession };
                var gear = new Section { Place = equipment, Title = Section.EquippedGear };
                var bags = new Section { Place = equipment, Title = Section.EquippedBags };
                int number = 0;
                foreach (var bag in character.Bags ?? Enumerable.Empty<CharacterInventoryBag>())
                {
                    number++;
                    // An empty bag slot: no bag, so no slots in the game either.
                    if (bag == null) continue;
                    AddSection(place, $"Bag {number}", bag.Id, bag.Inventory);
                    bags.Slots.Add(new Slot { Place = equipment, Section = bags, Index = bags.Slots.Count, ItemId = bag.Id, Count = 1 });
                }
                foreach (var item in character.Equipment ?? Enumerable.Empty<CharacterEquipmentItem>())
                {
                    if (item == null) continue;
                    // Legendary Armory gear is listed in the armory too, so only the character's view shows it here.
                    var location = item.Location?.Value;
                    gear.Slots.Add(new Slot
                    {
                        Place = equipment, Section = gear, Index = gear.Slots.Count, ItemId = item.Id, Count = 1,
                        EquipSlot = item.Slot?.RawValue,
                        EquippedNow = location == null || location == ItemEquipmentLocationType.Equipped || location == ItemEquipmentLocationType.EquippedFromLegendaryArmory,
                        FromArmory = location == ItemEquipmentLocationType.LegendaryArmory || location == ItemEquipmentLocationType.EquippedFromLegendaryArmory,
                        Skin = item.Skin,
                        Upgrades = item.Upgrades?.ToList(),
                        Infusions = item.Infusions?.ToList(),
                        Binding = item.Binding?.ToString(),
                        BoundTo = item.BoundTo,
                        Tabs = item.Tabs?.ToList(),
                    });
                }
                equipment.Sections.Add(gear);
                equipment.Sections.Add(bags);
                place.Equipment = equipment;
                return place;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                if (logFailure) Logger.Warn(ex, $"Couldn't read {name}'s bags.");
                return null;
            }
        }

        private static void AddSection(Place place, string title, int iconItemId, IEnumerable<AccountItem> items)
        {
            var section = new Section { Place = place, Title = title, IconItemId = iconItemId };
            int index = 0;
            foreach (var item in items ?? Enumerable.Empty<AccountItem>())
            {
                var slot = new Slot { Place = place, Section = section, Index = index++ };
                if (item != null)
                {
                    slot.ItemId = item.Id;
                    slot.Count = item.Count;
                    slot.Charges = item.Charges;
                    slot.Skin = item.Skin;
                    slot.Upgrades = item.Upgrades?.ToList();
                    slot.Infusions = item.Infusions?.ToList();
                    slot.Binding = item.Binding?.ToString();
                    slot.BoundTo = item.BoundTo;
                }
                section.Slots.Add(slot);
            }
            place.Sections.Add(section);
        }

        /// <summary>The material storage as the game shows it: by category, every material in it, held or not.</summary>
        private static Place MaterialStorage(IEnumerable<AccountMaterial> materials, List<MaterialCategory> categories)
        {
            var place = new Place { Kind = PlaceKind.Materials, Name = "Material Storage" };
            var counts = new Dictionary<int, int>();
            foreach (var material in materials ?? Enumerable.Empty<AccountMaterial>())
                if (material != null) counts[material.Id] = material.Count;

            foreach (var category in categories)
            {
                var section = new Section { Place = place, Title = category.Name };
                int index = 0;
                foreach (int id in category.Items ?? new List<int>())
                {
                    counts.TryGetValue(id, out int count);
                    section.Slots.Add(new Slot { Place = place, Section = section, Index = index++, ItemId = id, Count = count });
                }
                place.Sections.Add(section);
            }
            return place;
        }

        private async Task LoadUnlocksAsync(AccountSnapshot snapshot, CancellationToken ct)
        {
            var account = _api.Gw2ApiClient.V2.Account;
            var unlocks = snapshot.Unlocks;

            // Each is optional: one failing leaves its kind unknown rather than stopping the rest.
            async Task Read(string what, Func<Task<IEnumerable<int>>> read, HashSet<int> into)
            {
                try
                {
                    foreach (int id in await read()) into.Add(id);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    Logger.Warn(ex, $"Couldn't read the account's {what}.");
                    unlocks.Failed.Add(what);
                }
            }

            await Read("skins", async () => await account.Skins.GetAsync(ct), unlocks.Skins);
            await Read("dyes", async () => await account.Dyes.GetAsync(ct), unlocks.Dyes);
            await Read("recipes", async () => await account.Recipes.GetAsync(ct), unlocks.Recipes);
            await Read("miniatures", async () => await account.Minis.GetAsync(ct), unlocks.Minis);
            await Read("novelties", async () => await account.Novelties.GetAsync(ct), unlocks.Novelties);
            await Read("outfits", async () => await account.Outfits.GetAsync(ct), unlocks.Outfits);
            await Read("gliders", async () => await account.Gliders.GetAsync(ct), unlocks.Gliders);
            await Read("mail carriers", async () => await account.MailCarriers.GetAsync(ct), unlocks.MailCarriers);
            await Read("finishers", async () => (await account.Finishers.GetAsync(ct)).Select(f => f.Id), unlocks.Finishers);
            try
            {
                foreach (var entry in await account.LegendaryArmory.GetAsync(ct)) unlocks.Armory[entry.Id] = entry.Count;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                Logger.Warn(ex, "Couldn't read the account's Legendary Armory.");
                unlocks.Failed.Add("Legendary Armory");
            }
            snapshot.HasUnlocks = true;
        }
    }

    /// <summary>What <see cref="AccountData.LoadAsync"/> read.</summary>
    internal sealed class AccountSnapshot
    {
        public DateTime LoadedUtc;
        /// <summary>The account's name, to tell whether a saved list is this account's; null if it couldn't be read.</summary>
        public string AccountName;
        /// <summary>The places advice is given for: characters' bags, shared slots, bank, material storage.</summary>
        public List<Place> Places = new List<Place>();
        /// <summary>Searched-only places that aren't a character's: the Legendary Armory, the Trading Post's delivery box and orders.</summary>
        public List<Place> Extra = new List<Place>();
        /// <summary>Whether the Trading Post was read (the key allows it).</summary>
        public bool HasTradingPost;
        /// <summary>Coins waiting in the Trading Post's delivery box.</summary>
        public int DeliveryCoins;
        public bool HasUnlocks;
        public AccountUnlocks Unlocks = new AccountUnlocks();
        public bool HasProgression;
        /// <summary>Achievements the account has progress in: whether done, and the parts (bits) it has.</summary>
        public Dictionary<int, (bool done, HashSet<int> bits)> Achievements = new Dictionary<int, (bool, HashSet<int>)>();

        public Place MaterialStorage => Places.FirstOrDefault(p => p.Kind == PlaceKind.Materials);

        public IEnumerable<Slot> AllSlots => Places.SelectMany(p => p.Slots);

        /// <summary>The places that are only searched: each character's equipment, then <see cref="Extra"/>.</summary>
        public IEnumerable<Place> SearchOnly => Places.Where(p => p.Equipment != null).Select(p => p.Equipment).Concat(Extra);

        /// <summary>Every place, in the game's order: each character's bags and then its equipment, then the rest, then <see cref="Extra"/>.</summary>
        public IEnumerable<Place> Everywhere => Places.SelectMany(p => p.Equipment != null ? new[] { p, p.Equipment } : new[] { p }).Concat(Extra);
    }

    internal sealed class AccountUnlocks
    {
        public HashSet<int> Skins = new HashSet<int>();
        public HashSet<int> Dyes = new HashSet<int>();
        public HashSet<int> Recipes = new HashSet<int>();
        public HashSet<int> Minis = new HashSet<int>();
        public HashSet<int> Novelties = new HashSet<int>();
        public HashSet<int> Outfits = new HashSet<int>();
        public HashSet<int> Gliders = new HashSet<int>();
        public HashSet<int> MailCarriers = new HashSet<int>();
        public HashSet<int> Finishers = new HashSet<int>();
        /// <summary>Legendary Armory items to how many the account has in it.</summary>
        public Dictionary<int, int> Armory = new Dictionary<int, int>();
        /// <summary>Kinds that couldn't be read, so their advice is left out.</summary>
        public HashSet<string> Failed = new HashSet<string>();
    }
}
