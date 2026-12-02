using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Blish_HUD;
using Bytex.ModuleShared;
using Newtonsoft.Json;

namespace Bytex.InventoryCleanup.Data
{
    /// <summary>
    /// The public GW2 API's data the advice needs, none of it typed in by hand: item details, Trading Post prices, what
    /// material storage holds, which items unlock what, which collections want which items, the Legendary Armory's
    /// limits, and which recipes use an item. Kept in cache files in the module's folder, fetched again after a game
    /// update or once they're old; items are fetched only when an id isn't cached yet.
    /// </summary>
    internal sealed class GameData
    {
        private static readonly Logger Logger = Logger.GetLogger<GameData>();
        private const string Api = RateLimitedHttp.Api;
        private const int PageSize = 200; // the API's most ids per request

        // Item details rarely change, and a new id is fetched when it's first seen, so they're kept a month.
        private static readonly TimeSpan ItemsMaxAge = TimeSpan.FromDays(30);
        // Collections, unlocks and recipes are added with game updates, so they're fetched again after one, or a week.
        private static readonly TimeSpan StaticMaxAge = TimeSpan.FromDays(7);
        private static readonly TimeSpan PricesMaxAge = TimeSpan.FromMinutes(10);

        private readonly string _directory;
        private readonly RateLimitedHttp _web;

        private CacheFile<Dictionary<int, ItemInfo>> _items;
        private CacheFile<StaticData> _static;
        private CacheFile<Dictionary<int, List<CollectionUse>>> _collections;
        private const string CollectionsFile = "cache-collections.json";
        private CacheFile<Dictionary<int, List<RecipeUse>>> _recipes;
        private readonly Dictionary<int, (Price price, DateTime atUtc)> _prices = new Dictionary<int, (Price, DateTime)>();

        public GameData(string directory, RateLimitedHttp web)
        {
            _directory = directory;
            _web = web;
        }

        /// <summary>The game build Mumble reports; 0 before the game has started.</summary>
        private static int Build => GameService.Gw2Mumble.IsAvailable ? GameService.Gw2Mumble.Info.BuildId : 0;

        // ---- Items ----

        /// <summary>Details of the items, in the language given (the API's code: en, de, fr, es, zh).</summary>
        public async Task<Dictionary<int, ItemInfo>> ItemsAsync(IEnumerable<int> ids, string language, CancellationToken ct)
        {
            string file = $"cache-items-{language}.json";
            if (_items == null || _items.Language != language)
                _items = Load<Dictionary<int, ItemInfo>>(file, language, ItemsMaxAge, buildMatters: false) ?? New(new Dictionary<int, ItemInfo>(), language);

            var missing = ids.Where(id => id > 0).Distinct().Where(id => !_items.Data.ContainsKey(id)).ToList();
            if (missing.Count > 0)
            {
                foreach (var page in Pages(missing))
                {
                    var found = await TryGetAsync<List<ItemInfo>>($"{Api}items?ids={string.Join(",", page)}&lang={language}", ct);
                    foreach (var item in found ?? new List<ItemInfo>()) _items.Data[item.Id] = item;
                }
                Save(file, _items);
            }

            var result = new Dictionary<int, ItemInfo>();
            foreach (int id in ids)
                if (_items.Data.TryGetValue(id, out var item)) result[id] = item;
            return result;
        }

        /// <summary>Details of the items already in the cache file, fetching nothing: for showing the saved list at once.</summary>
        public Dictionary<int, ItemInfo> CachedItems(IEnumerable<int> ids, string language)
        {
            if (_items == null || _items.Language != language)
                _items = Load<Dictionary<int, ItemInfo>>($"cache-items-{language}.json", language, ItemsMaxAge, buildMatters: false) ?? New(new Dictionary<int, ItemInfo>(), language);
            var result = new Dictionary<int, ItemInfo>();
            foreach (int id in ids)
                if (_items.Data.TryGetValue(id, out var item)) result[id] = item;
            return result;
        }

        // ---- Prices ----

        /// <summary>Trading Post prices of the items that can be traded; items that can't are left out.</summary>
        public async Task<Dictionary<int, Price>> PricesAsync(IEnumerable<int> ids, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var wanted = ids.Where(id => id > 0).Distinct().ToList();
            var stale = wanted.Where(id => !_prices.TryGetValue(id, out var p) || now - p.atUtc > PricesMaxAge).ToList();
            foreach (var page in Pages(stale))
            {
                var found = await TryGetAsync<List<PriceDto>>($"{Api}commerce/prices?ids={string.Join(",", page)}", ct);
                var got = new HashSet<int>();
                foreach (var price in found ?? new List<PriceDto>())
                {
                    _prices[price.Id] = (new Price { Buy = price.Buys?.UnitPrice ?? 0, Sell = price.Sells?.UnitPrice ?? 0 }, now);
                    got.Add(price.Id);
                }
                // Not traded: remembered too, so it isn't asked again for a while.
                if (found != null)
                    foreach (int id in page.Where(id => !got.Contains(id))) _prices[id] = (null, now);
            }

            var result = new Dictionary<int, Price>();
            foreach (int id in wanted)
                if (_prices.TryGetValue(id, out var p) && p.price != null) result[id] = p.price;
            return result;
        }

        // ---- Collections, unlocks, materials, the Legendary Armory ----

        /// <summary>The data that changes only with game updates, in the language given (for collection and category names).</summary>
        public async Task<StaticData> StaticAsync(string language, CancellationToken ct)
        {
            const string file = "cache-static.json";
            if (_static == null || _static.Language != language || IsStale(_static, StaticMaxAge, buildMatters: true))
                _static = Load<StaticData>(file, language, StaticMaxAge, buildMatters: true);
            if (_static != null) return _static.Data;

            var data = new StaticData();

            // Small lists, fetched together (a few at a time: RateLimitedHttp).
            var materialsTask = _web.GetApiAsync<List<MaterialCategory>>($"{Api}materials?ids=all&lang={language}", ct);
            var armoryTask = _web.GetApiAsync<List<ArmoryDto>>($"{Api}legendaryarmory?ids=all", ct);
            var minisTask = _web.GetApiAsync<List<MiniDto>>($"{Api}minis?ids=all", ct);
            var unlockTasks = new[]
            {
                (UnlockKind.Novelty, TryGetAsync<List<UnlockDto>>($"{Api}novelties?ids=all", ct)),
                (UnlockKind.Glider, TryGetAsync<List<UnlockDto>>($"{Api}gliders?ids=all", ct)),
                (UnlockKind.MailCarrier, TryGetAsync<List<UnlockDto>>($"{Api}mailcarriers?ids=all", ct)),
                (UnlockKind.Finisher, TryGetAsync<List<UnlockDto>>($"{Api}finishers?ids=all", ct)),
                (UnlockKind.Outfit, TryGetAsync<List<UnlockDto>>($"{Api}outfits?ids=all", ct)),
            };

            data.Materials = (await materialsTask).OrderBy(m => m.Order).ToList();
            data.ArmoryMax = (await armoryTask).ToDictionary(a => a.Id, a => a.MaxCount);
            // Unlock items the item details don't name the unlock of.
            foreach (var mini in (await minisTask).Where(m => m.ItemId > 0)) data.Unlocks[mini.ItemId] = new UnlockRef { Kind = UnlockKind.Mini, Id = mini.Id };
            foreach (var (kind, task) in unlockTasks)
                foreach (var unlock in await task ?? new List<UnlockDto>())
                    foreach (int item in (unlock.UnlockItems ?? new List<int>()).Concat(unlock.UnlockItem ?? new List<int>()).Where(i => i > 0))
                        data.Unlocks[item] = new UnlockRef { Kind = kind, Id = unlock.Id };

            _static = New(data, language);
            Save(file, _static);
            Logger.Info($"Fetched game data: {data.Materials.Count} material categories, {data.Unlocks.Count} unlock items.");
            return data;
        }

        /// <summary>Whether the collections are cached and current, so <see cref="CollectionsAsync"/> returns at once.</summary>
        public bool HasCollections(string language)
        {
            if (_collections == null || _collections.Language != language || IsStale(_collections, StaticMaxAge, buildMatters: true))
                _collections = Load<Dictionary<int, List<CollectionUse>>>(CollectionsFile, language, StaticMaxAge, buildMatters: true);
            return _collections != null;
        }

        /// <summary>
        /// Items to the collections (achievements with item parts) that want them. Every achievement is read for this,
        /// about 40 pages of 200 that take a few seconds each, so it's done after the advice is first shown, and kept
        /// in its own cache file.
        /// </summary>
        public async Task<Dictionary<int, List<CollectionUse>>> CollectionsAsync(string language, CancellationToken ct)
        {
            if (HasCollections(language)) return _collections.Data;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var collections = new Dictionary<int, List<CollectionUse>>();
            var achievementIds = await _web.GetApiAsync<List<int>>($"{Api}achievements", ct);
            var pages = await Task.WhenAll(Pages(achievementIds).Select(page =>
                TryGetAsync<List<AchievementDto>>($"{Api}achievements?ids={string.Join(",", page)}&lang={language}", ct)));
            foreach (var achievement in pages.Where(p => p != null).SelectMany(p => p))
            {
                if (achievement.Bits == null) continue;
                for (int bit = 0; bit < achievement.Bits.Count; bit++)
                {
                    var part = achievement.Bits[bit];
                    if (part.Type != "Item" || part.Id <= 0) continue;
                    if (!collections.TryGetValue(part.Id, out var uses)) collections[part.Id] = uses = new List<CollectionUse>();
                    uses.Add(new CollectionUse { AchievementId = achievement.Id, Name = achievement.Name, Bit = bit });
                }
            }
            _collections = New(collections, language);
            Save(CollectionsFile, _collections);
            Logger.Info($"Fetched {achievementIds.Count:N0} achievements in {watch.Elapsed.TotalSeconds:F0} s: {collections.Count:N0} collection items.");
            return collections;
        }

        // ---- Recipes ----

        /// <summary>The recipes each item is an ingredient of, in crafting (not the Mystic Forge, which the API doesn't list).</summary>
        public async Task<Dictionary<int, List<RecipeUse>>> RecipesUsingAsync(IEnumerable<int> ids, CancellationToken ct)
        {
            const string file = "cache-recipes.json";
            if (_recipes == null || IsStale(_recipes, StaticMaxAge, buildMatters: true))
                _recipes = Load<Dictionary<int, List<RecipeUse>>>(file, "", StaticMaxAge, buildMatters: true) ?? New(new Dictionary<int, List<RecipeUse>>(), "");

            var missing = ids.Where(id => id > 0).Distinct().Where(id => !_recipes.Data.ContainsKey(id)).ToList();
            if (missing.Count > 0)
            {
                var recipeIds = new Dictionary<int, List<int>>();
                foreach (int id in missing)
                    recipeIds[id] = await TryGetAsync<List<int>>($"{Api}recipes/search?input={id}", ct) ?? new List<int>();

                var recipes = new Dictionary<int, RecipeUse>();
                foreach (var page in Pages(recipeIds.Values.SelectMany(r => r).Distinct().ToList()))
                    foreach (var recipe in await TryGetAsync<List<RecipeUse>>($"{Api}recipes?ids={string.Join(",", page)}", ct) ?? new List<RecipeUse>())
                        recipes[recipe.Id] = recipe;

                foreach (var entry in recipeIds)
                    _recipes.Data[entry.Key] = entry.Value.Where(recipes.ContainsKey).Select(r => recipes[r]).ToList();
                Save(file, _recipes);
            }

            var result = new Dictionary<int, List<RecipeUse>>();
            foreach (int id in ids)
                if (_recipes.Data.TryGetValue(id, out var uses)) result[id] = uses;
            return result;
        }

        // ---- Cache files ----

        private sealed class CacheFile<T>
        {
            public int Version { get; set; }
            public int Build { get; set; }
            public string Language { get; set; }
            public DateTime SavedUtc { get; set; }
            public T Data { get; set; }
        }

        // Raised when the files' layout changes, so old files are fetched again. 2: collections in their own file.
        // 3: armor's weight class, for what it salvages into.
        private const int CacheVersion = 3;

        private static CacheFile<T> New<T>(T data, string language) =>
            new CacheFile<T> { Version = CacheVersion, Build = Build, Language = language, SavedUtc = DateTime.UtcNow, Data = data };

        private static bool IsStale<T>(CacheFile<T> file, TimeSpan maxAge, bool buildMatters) =>
            file.Version != CacheVersion || DateTime.UtcNow - file.SavedUtc > maxAge
            || buildMatters && Build != 0 && file.Build != 0 && file.Build != Build;

        private CacheFile<T> Load<T>(string name, string language, TimeSpan maxAge, bool buildMatters) where T : class
        {
            string path = Path.Combine(_directory, name);
            try
            {
                if (!File.Exists(path)) return null;
                var file = JsonConvert.DeserializeObject<CacheFile<T>>(File.ReadAllText(path));
                if (file?.Data == null || file.Language != language || IsStale(file, maxAge, buildMatters)) return null;
                return file;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't read {name}; fetching it again.");
                return null;
            }
        }

        private void Save<T>(string name, CacheFile<T> file)
        {
            string path = Path.Combine(_directory, name);
            string temp = path + ".tmp";
            try
            {
                file.Build = Build != 0 ? Build : file.Build;
                File.WriteAllText(temp, JsonConvert.SerializeObject(file, new JsonSerializerSettings
                {
                    NullValueHandling = NullValueHandling.Ignore,
                    DefaultValueHandling = DefaultValueHandling.Ignore,
                }));
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch (Exception ex)
            {
                // Still usable this session.
                Logger.Warn(ex, $"Couldn't save {name}.");
                Blocked.Check(ex, path);
            }
        }

        // ---- HTTP ----

        private static IEnumerable<List<int>> Pages(List<int> ids)
        {
            for (int start = 0; start < ids.Count; start += PageSize) yield return ids.Skip(start).Take(PageSize).ToList();
        }

        /// <summary>
        /// The answer, or null if the API had nothing for it (it answers 404 when none of the ids exist, as for prices of
        /// items that can't be traded). Network failures are thrown as usual.
        /// </summary>
        private async Task<T> TryGetAsync<T>(string url, CancellationToken ct) where T : class
        {
            try
            {
                return await _web.GetApiAsync<T>(url, ct);
            }
            catch (HttpRequestException ex) when (ex.Message.EndsWith("HTTP 404", StringComparison.Ordinal))
            {
                return null;
            }
        }

        // Only the fields the advice needs; Json.NET skips the rest.
        private sealed class PriceDto
        {
            [JsonProperty("id")] public int Id { get; set; }
            [JsonProperty("buys")] public PriceSide Buys { get; set; }
            [JsonProperty("sells")] public PriceSide Sells { get; set; }
        }

        private sealed class PriceSide { [JsonProperty("unit_price")] public int UnitPrice { get; set; } }
        private sealed class ArmoryDto
        {
            [JsonProperty("id")] public int Id { get; set; }
            [JsonProperty("max_count")] public int MaxCount { get; set; }
        }

        private sealed class MiniDto
        {
            [JsonProperty("id")] public int Id { get; set; }
            [JsonProperty("item_id")] public int ItemId { get; set; }
        }

        private sealed class UnlockDto
        {
            [JsonProperty("id")] public int Id { get; set; }
            // Most list unlock_items; novelties have unlock_item, also a list.
            [JsonProperty("unlock_items")] public List<int> UnlockItems { get; set; }
            [JsonProperty("unlock_item")] public List<int> UnlockItem { get; set; }
        }

        private sealed class AchievementDto
        {
            [JsonProperty("id")] public int Id { get; set; }
            [JsonProperty("name")] public string Name { get; set; }
            [JsonProperty("bits")] public List<BitDto> Bits { get; set; }
        }

        private sealed class BitDto
        {
            [JsonProperty("type")] public string Type { get; set; }
            [JsonProperty("id")] public int Id { get; set; }
        }
    }

    /// <summary>What <see cref="GameData.StaticAsync"/> gives.</summary>
    internal sealed class StaticData
    {
        public List<MaterialCategory> Materials { get; set; } = new List<MaterialCategory>();
        /// <summary>Legendary Armory items, to how many of each it holds.</summary>
        public Dictionary<int, int> ArmoryMax { get; set; } = new Dictionary<int, int>();
        /// <summary>Unlock items to what they unlock, for the kinds the item details don't say.</summary>
        public Dictionary<int, UnlockRef> Unlocks { get; set; } = new Dictionary<int, UnlockRef>();
        /// <summary>Items to the collections that want them; filled in by <see cref="GameData.CollectionsAsync"/>.</summary>
        [JsonIgnore] public Dictionary<int, List<CollectionUse>> Collections { get; set; } = new Dictionary<int, List<CollectionUse>>();
    }

    internal sealed class UnlockRef
    {
        public UnlockKind Kind { get; set; }
        public int Id { get; set; }
    }
}
