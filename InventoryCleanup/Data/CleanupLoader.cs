using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blish_HUD;
using Blish_HUD.Modules.Managers;
using Bytex.InventoryCleanup.Advice;
using Bytex.ModuleShared;
using Gw2Sharp.WebApi;

namespace Bytex.InventoryCleanup.Data
{
    /// <summary>Everything the window and Display in Inventory show: the account's slots, each with its verdict.</summary>
    internal sealed class CleanupResult
    {
        public AccountSnapshot Account;
        public Dictionary<int, ItemInfo> Items = new Dictionary<int, ItemInfo>();
        public Dictionary<int, Price> Prices = new Dictionary<int, Price>();
        /// <summary>What the data couldn't tell, for the status line: missing permissions, the wiki unreachable.</summary>
        public List<string> Problems = new List<string>();
        /// <summary>The list saved by the last session, shown until the API has answered: no prices, and its advice is the last session's.</summary>
        public bool FromCache;
        /// <summary>The saved list came with the last session's advice (files saved before it was kept have none).</summary>
        public bool SavedAdvice;

        /// <summary>Every slot has its advice: a fresh load, or a saved list that kept it.</summary>
        public bool HasAdvice => !FromCache || SavedAdvice;

        public ItemInfo Item(int id) => Items.TryGetValue(id, out var item) ? item : null;

        /// <summary>How many slots have each advice, outside material storage.</summary>
        public Dictionary<AdviceKind, int> Counts()
        {
            var counts = new Dictionary<AdviceKind, int>();
            foreach (var slot in Account.AllSlots.Where(s => s.Verdict != null && s.Place.Kind != PlaceKind.Materials || s.Verdict?.Advice == AdviceKind.Refine))
                counts[slot.Verdict.Advice] = (counts.TryGetValue(slot.Verdict.Advice, out int n) ? n : 0) + 1;
            return counts;
        }

        public Place Character(string name) =>
            name == null ? null : Account.Places.FirstOrDefault(p => p.Kind == PlaceKind.Character && p.Name == name);
    }

    /// <summary>
    /// Fetches the account, the game data and the wiki's, then works out the advice, off the update thread, one load at
    /// a time. The newest result is in <see cref="Current"/>; <see cref="Updated"/> is raised on Blish HUD's update
    /// thread whenever it or <see cref="Status"/> changes.
    /// </summary>
    internal sealed class CleanupLoader : IDisposable
    {
        private static readonly Logger Logger = Logger.GetLogger<CleanupLoader>();
        private const int Ectoplasm = 19721;

        private readonly AccountData _account;
        private readonly GameData _game;
        private readonly WikiData _wiki;
        private readonly RateLimitedHttp _web;
        private readonly Overrides _overrides;
        private readonly Func<AdviceOptions> _options;
        private readonly Func<bool> _useWiki;
        private readonly AccountCache _cache;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1);

        private volatile CleanupResult _current;
        private volatile string _status = "";
        private StaticData _static;
        private Dictionary<int, List<RecipeUse>> _recipes = new Dictionary<int, List<RecipeUse>>();
        private Dictionary<int, WikiItem> _wikiItems = new Dictionary<int, WikiItem>();

        public CleanupResult Current => _current;
        public string Status => _status;
        public bool Loading { get; private set; }

        // What a run reading the GW2 API is doing when it has no status of its own; null while none runs.
        private volatile string _fetching;
        // The status set during that run; an earlier run's (an error, say) isn't this one's.
        private volatile string _fetchStatus;

        /// <summary>
        /// While the account is being read from the GW2 API (not while the saved list loads or the advice is worked out
        /// again), what it's doing, for the corner icon's spinner; null otherwise.
        /// </summary>
        public string FetchMessage
        {
            get
            {
                string fetching = _fetching, status = _fetchStatus;
                return fetching == null ? null : string.IsNullOrEmpty(status) ? fetching : status;
            }
        }

        public event Action Updated;

        public CleanupLoader(Gw2ApiManager api, string directory, string version, Overrides overrides, Func<AdviceOptions> options, Func<bool> useWiki)
        {
            _web = new RateLimitedHttp($"InventoryCleanup/{version}");
            _account = new AccountData(api);
            _game = new GameData(directory, _web);
            _wiki = new WikiData(directory, _web);
            _cache = new AccountCache(directory);
            _overrides = overrides;
            _options = options;
            _useWiki = useWiki;
        }

        public bool CanRead => _account.CanRead;

        /// <summary>The item's English wiki page, if the wiki data has it.</summary>
        public string WikiPageOf(int itemId) => _wikiItems.TryGetValue(itemId, out var wiki) ? wiki.Page : null;

        /// <summary>
        /// Shows the list saved by the last session, with the item details already cached, until the first load is
        /// done. Does nothing once something has been loaded.
        /// </summary>
        public Task LoadSavedAsync() => RunAsync(ct =>
        {
            if (_current != null) return Task.CompletedTask;
            var account = _cache.Load();
            if (account == null) return Task.CompletedTask;
            var ids = new HashSet<int>(account.Everywhere.SelectMany(p => p.Slots).Where(s => !s.IsEmpty)
                .SelectMany(s => new[] { s.ItemId }.Concat(s.Upgrades ?? new List<int>()).Concat(s.Infusions ?? new List<int>())));
            foreach (var section in account.Everywhere.SelectMany(p => p.Sections).Where(s => s.IconItemId > 0)) ids.Add(section.IconItemId);
            var result = new CleanupResult
            {
                Account = account, FromCache = true, Items = _game.CachedItems(ids, LanguageCode()),
                SavedAdvice = account.AllSlots.Any(s => s.Verdict != null),
            };
            Logger.Info($"Showing the saved list of {account.AllSlots.Count(s => !s.IsEmpty):N0} items from {account.LoadedUtc.ToLocalTime():g}"
                        + $"{(result.SavedAdvice ? ", with its advice," : "")} until the API answers.");
            Publish(result);
            return Task.CompletedTask;
        });

        /// <summary>Reads everything again. Does nothing if a load is already running.</summary>
        public Task RefreshAsync() => RunAsync(LoadAllAsync, fetching: "Reading your items from the GW2 API…");

        /// <summary>Reads one character's bags again (after the player moved things), keeping the rest.</summary>
        public Task RefreshCharacterAsync(string name) =>
            RunAsync(ct => LoadCharacterAsync(name, ct), fetching: $"Reading {name}'s bags from the GW2 API…");

        /// <summary>Works out the advice again from the data already fetched, after a setting or chosen advice changed.</summary>
        public Task ReadviseAsync() => RunAsync(async ct =>
        {
            var current = _current;
            if (current == null || current.FromCache) return;
            await Task.Run(() => Advise(current), ct);
            _cache.Save(current.Account);
            Publish(current);
        }, wait: true);

        /// <param name="fetching">For a run that reads the GW2 API, what it's doing (see <see cref="FetchMessage"/>).</param>
        private async Task RunAsync(Func<CancellationToken, Task> load, bool wait = false, string fetching = null)
        {
            var ct = ModuleLifetime.Token;
            if (!await _one.WaitAsync(wait ? Timeout.Infinite : 0, ct).ConfigureAwait(false)) return;
            Loading = true;
            _fetchStatus = null;
            _fetching = fetching;
            try
            {
                await load(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Unloading.
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Couldn't load the account's items.");
                SetStatus("Couldn't load your items. Try Refresh in a moment; the Blish HUD log has the details.");
            }
            finally
            {
                Loading = false;
                _fetching = null;
                _one.Release();
                RaiseUpdated();
            }
        }

        private async Task LoadAllAsync(CancellationToken ct)
        {
            if (!_account.CanRead)
            {
                Logger.Info("Not loading: the API key doesn't give the account, characters and inventories permissions yet.");
                SetStatus("Add an API key with the account, characters and inventories permissions in Blish HUD's settings (API Keys), and allow Inventory Cleanup to use it.");
                return;
            }
            var options = _options();
            string language = LanguageCode();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Logger.Info("Loading the account's items.");

            SetStatus("Getting game data…");
            _static = await _game.StaticAsync(language, ct);
            bool haveCollections = _game.HasCollections(language);
            if (haveCollections) _static.Collections = await _game.CollectionsAsync(language, ct);
            Logger.Info($"Game data ready after {watch.Elapsed.TotalSeconds:F1} s.");

            SetStatus("Reading your characters, bank and material storage…");
            var account = await _account.LoadAsync(_static.Materials, ct);
            Logger.Info($"Read {account.Places.Count} places ({account.AllSlots.Count(s => !s.IsEmpty):N0} items) after {watch.Elapsed.TotalSeconds:F1} s; unlocks {(account.HasUnlocks ? "read" : "not allowed")}, progression {(account.HasProgression ? "read" : "not allowed")}.");
            var result = new CleanupResult { Account = account };
            await FillAsync(result, options, language, ct);
            _cache.Save(account);
            Logger.Info($"Advice ready after {watch.Elapsed.TotalSeconds:F1} s.");

            // Collections need every achievement read, which takes a minute the first time: the advice is shown without
            // them first, then worked out again.
            if (!haveCollections && account.HasProgression)
            {
                SetStatus("Reading collections from every achievement (the first time only, about a minute)…");
                _static.Collections = await _game.CollectionsAsync(language, ct);
                Advise(result);
                Publish(result);
                SetStatus("");
                Logger.Info($"Advice with collections ready after {watch.Elapsed.TotalSeconds:F1} s.");
            }
        }

        private async Task LoadCharacterAsync(string name, CancellationToken ct)
        {
            var current = _current;
            if (current == null || current.FromCache || string.IsNullOrEmpty(name) || !_account.CanRead) return;
            var place = await _account.LoadCharacterAsync(name, ct);
            if (place == null) return;
            var old = current.Character(name);
            place.Profession = place.Profession ?? old?.Profession;

            // A copy of the account with this character's new bags, so what's shown never changes halfway.
            var account = new AccountSnapshot
            {
                LoadedUtc = current.Account.LoadedUtc,
                AccountName = current.Account.AccountName,
                Extra = current.Account.Extra,
                HasTradingPost = current.Account.HasTradingPost,
                DeliveryCoins = current.Account.DeliveryCoins,
                HasUnlocks = current.Account.HasUnlocks,
                Unlocks = current.Account.Unlocks,
                HasProgression = current.Account.HasProgression,
                Achievements = current.Account.Achievements,
            };
            account.Places.AddRange(current.Account.Places.Select(p => p == old ? place : p));
            if (old == null) account.Places.Insert(0, place);
            var result = new CleanupResult { Account = account };
            await FillAsync(result, _options(), LanguageCode(), ct, quiet: true);
            // Saved with its advice, so the next session's Display in Inventory has this character's bags as they are now.
            _cache.Save(account);
        }

        /// <summary>Fetches the items, prices, recipes and wiki data the account's slots need, and advises.</summary>
        private async Task FillAsync(CleanupResult result, AdviceOptions options, string language, CancellationToken ct, bool quiet = false)
        {
            var account = result.Account;
            var slots = account.AllSlots.Where(s => !s.IsEmpty).ToList();
            // Searched-only places (equipment, Legendary Armory, Trading Post) need their items' details too, not advice.
            var searched = account.SearchOnly.SelectMany(p => p.Slots).Where(s => !s.IsEmpty).ToList();
            var ids = new HashSet<int>(slots.Concat(searched).Select(s => s.ItemId));
            foreach (var section in account.Places.SelectMany(p => p.Sections).Where(s => s.IconItemId > 0)) ids.Add(section.IconItemId);
            foreach (var slot in slots.Concat(searched))
                foreach (int upgrade in (slot.Upgrades ?? new List<int>()).Concat(slot.Infusions ?? new List<int>())) ids.Add(upgrade);

            if (!quiet) SetStatus($"Getting details of {ids.Count:N0} items…");
            var items = await _game.ItemsAsync(ids, language, ct);

            var materials = new HashSet<int>(_static.Materials.SelectMany(c => c.Items ?? new List<int>()));
            var totals = slots.GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.Sum(s => s.Count));

            // The wiki: salvage, collections, festivals for everything outside material storage; recipe uses for what
            // might be sold or thrown away; contents of containers.
            Dictionary<int, WikiItem> wiki = _wikiItems;
            bool wikiOk = false;
            if (_useWiki())
            {
                if (!quiet) SetStatus("Asking the wiki about your items…");
                var outside = new HashSet<int>(slots.Where(s => s.Place.Kind != PlaceKind.Materials).Select(s => s.ItemId));
                var usedInFor = new HashSet<int>(outside.Where(id => items.TryGetValue(id, out var i) && !i.IsEquipment && !materials.Contains(id) && i.Type != "Container"));
                var contentsFor = new HashSet<int>(outside.Where(id => items.TryGetValue(id, out var i) && i.Type == "Container"));
                var wikiWatch = System.Diagnostics.Stopwatch.StartNew();
                wiki = _wikiItems = await _wiki.ItemsAsync(outside, usedInFor, contentsFor, ct);
                wikiOk = !_wiki.Unreachable;
                if (!quiet) Logger.Info($"Wiki data for {outside.Count:N0} items in {wikiWatch.Elapsed.TotalSeconds:F1} s{(wikiOk ? "" : " (the wiki couldn't be reached)")}.");
            }

            // Crafting recipes: for refining what there's a lot of; and, without the wiki, to know what's used in crafting
            // before advising to sell or throw it away.
            var recipeFor = new HashSet<int>(totals.Where(t => t.Value >= options.RefineAbove).Select(t => t.Key));
            if (!wikiOk)
                foreach (var slot in slots.Where(s => s.Place.Kind != PlaceKind.Materials))
                    if (items.TryGetValue(slot.ItemId, out var item) && !item.IsEquipment && !materials.Contains(item.Id)) recipeFor.Add(item.Id);
            if (!quiet && recipeFor.Count > 0) SetStatus("Looking up recipes…");
            _recipes = await _game.RecipesUsingAsync(recipeFor, ct);

            // Refined outputs and their other ingredients, and what gear salvages into, for names, icons and prices.
            var extra = _recipes.Values.SelectMany(r => r).Where(r => r.IsRefinement)
                .SelectMany(r => new[] { r.OutputItemId }.Concat((r.Ingredients ?? new List<Ingredient>()).Select(i => i.Id)))
                .Concat(SalvageMaterialIds())
                .Where(id => id > 0 && !items.ContainsKey(id)).Distinct().ToList();
            if (extra.Count > 0)
                foreach (var entry in await _game.ItemsAsync(extra, language, ct)) items[entry.Key] = entry.Value;

            if (!quiet) SetStatus("Getting Trading Post prices…");
            var priceIds = new HashSet<int>(items.Values.Where(i => !i.AlwaysBound).Select(i => i.Id).Concat(SalvageMaterialIds())) { Ectoplasm };
            foreach (var page in wiki.Values.Where(w => w.SalvagesInto != null).SelectMany(w => w.SalvagesInto))
            {
                int id = _wiki.IdOfPage(page);
                if (id > 0) priceIds.Add(id);
            }
            result.Prices = await _game.PricesAsync(priceIds, ct);
            result.Items = items;

            Advise(result);

            if (!account.HasUnlocks) result.Problems.Add("Allow the unlocks permission to check unlock items.");
            else if (account.Unlocks.Failed.Count > 0) result.Problems.Add($"Couldn't read your {string.Join(", ", account.Unlocks.Failed)}.");
            if (!account.HasProgression) result.Problems.Add("Allow the progression permission to check collection items.");
            if (!account.HasTradingPost) result.Problems.Add("Allow the tradingpost permission to search your Trading Post orders.");
            if (_useWiki() && !wikiOk) result.Problems.Add("The wiki couldn't be reached, so some advice is missing.");

            Publish(result);
            SetStatus("");
        }

        /// <summary>The materials ordinary gear salvages into, from the wiki's salvage rules; none without the wiki.</summary>
        private IEnumerable<int> SalvageMaterialIds() =>
            _useWiki() && _wiki.Salvage != null ? _wiki.Salvage.Materials.Select(r => r.Id) : Enumerable.Empty<int>();

        private void Advise(CleanupResult result) => Advisor.Advise(new AdviceInput
        {
            Account = result.Account,
            Items = result.Items,
            Prices = result.Prices,
            Static = _static ?? new StaticData(),
            Recipes = _recipes,
            Wiki = _wikiItems,
            WikiPageId = _wiki.IdOfPage,
            Salvage = _useWiki() ? _wiki.Salvage : null,
            Overrides = _overrides,
            Options = _options(),
        });

        private void Publish(CleanupResult result)
        {
            _current = result;
            RaiseUpdated();
        }

        private void SetStatus(string status)
        {
            _status = status ?? "";
            _fetchStatus = _status;
            RaiseUpdated();
        }

        private void RaiseUpdated() => GameService.Overlay.QueueMainThreadUpdate(_ =>
        {
            if (!ModuleLifetime.Ended) Updated?.Invoke();
        });

        /// <summary>Blish HUD's language as the API's code; the API has no Korean, so English stands in.</summary>
        private static string LanguageCode() => GameService.Overlay.UserLocale.Value switch
        {
            Locale.German => "de",
            Locale.French => "fr",
            Locale.Spanish => "es",
            Locale.Chinese => "zh",
            _ => "en",
        };

        public void Dispose()
        {
            _cache.Flush();
            _web.Dispose();
        }
    }
}
