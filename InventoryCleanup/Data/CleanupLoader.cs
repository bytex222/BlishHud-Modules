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
    /// <summary>
    /// Everything the window and Display in Inventory show: the account's slots, each with its verdict. Never changed
    /// once published: new advice comes as a new result (<see cref="Copy"/>), with a higher <see cref="Version"/>.
    /// </summary>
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
        /// <summary>When the advice and prices were refreshed without reading the account (<see cref="CleanupLoader.CanRead"/> was false); null otherwise.</summary>
        public DateTime? AdvisedUtc;
        /// <summary>Raised with every result published, so anything that remembers what it did for a result can tell a new one.</summary>
        public int Version;

        /// <summary>Every slot has its advice: a fresh load, or a saved list that kept it.</summary>
        public bool HasAdvice => !FromCache || SavedAdvice;

        public ItemInfo Item(int id) => Items.TryGetValue(id, out var item) ? item : null;

        /// <summary>How many slots have each advice, outside material storage (but refining there counts).</summary>
        public Dictionary<AdviceKind, int> Counts()
        {
            var counts = new Dictionary<AdviceKind, int>();
            foreach (var slot in Account.AllSlots.Where(s => (s.Verdict != null && s.Place.Kind != PlaceKind.Materials) || s.Verdict?.Advice == AdviceKind.Refine))
                counts[slot.Verdict.Advice] = (counts.TryGetValue(slot.Verdict.Advice, out int n) ? n : 0) + 1;
            return counts;
        }

        public Place Character(string name) =>
            name == null ? null : Account.Places.FirstOrDefault(p => p.Kind == PlaceKind.Character && p.Name == name);

        /// <summary>A new result with the same data, for publishing new advice for it.</summary>
        public CleanupResult Copy() => new CleanupResult
        {
            Account = Account, Items = Items, Prices = Prices, Problems = new List<string>(Problems),
            FromCache = FromCache, SavedAdvice = SavedAdvice, AdvisedUtc = AdvisedUtc,
        };
    }

    /// <summary>
    /// Fetches the account, the game data and the wiki's, then works out the advice, off the update thread, one load at
    /// a time. The newest result is in <see cref="Current"/>, put there (with its slots' verdicts) on Blish HUD's update
    /// thread, which then raises <see cref="ResultChanged"/>; <see cref="StatusChanged"/> is raised there whenever
    /// <see cref="Status"/> or <see cref="Loading"/> changes.
    /// </summary>
    internal sealed class CleanupLoader : IDisposable
    {
        private static readonly Logger Logger = Logger.GetLogger<CleanupLoader>();

        private readonly AccountData _account;
        private readonly GameData _game;
        private readonly WikiData _wiki;
        private readonly RateLimitedHttp _web;
        private readonly Overrides _overrides;
        private readonly Func<AdviceOptions> _options;
        private readonly Func<bool> _useWiki;
        private readonly AccountCache _cache;
        private readonly AdviceListStore _list;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1);

        private volatile CleanupResult _current;
        private volatile string _status = "";
        private int _version;
        private StaticData _static;
        private Dictionary<int, List<RecipeUse>> _recipes = new Dictionary<int, List<RecipeUse>>();
        // The Refine From the recipes were fetched for: lowering it needs more of them.
        private int _recipesFor = int.MaxValue;
        private Dictionary<int, WikiItem> _wikiItems = new Dictionary<int, WikiItem>();
        // Whether the last fill used the wiki (Use the Wiki's Data, read once per run).
        private bool _wikiUsed;
        private volatile bool _loading;

        public CleanupResult Current => _current;
        public string Status => _status;
        public bool Loading => _loading;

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

        /// <summary><see cref="Status"/> or <see cref="Loading"/> changed. On the update thread.</summary>
        public event Action StatusChanged;

        /// <summary><see cref="Current"/> is a new result. On the update thread.</summary>
        public event Action ResultChanged;

        public CleanupLoader(Gw2ApiManager api, string directory, string version, Overrides overrides, Func<AdviceOptions> options, Func<bool> useWiki)
        {
            _web = new RateLimitedHttp($"InventoryCleanup/{version}");
            _account = new AccountData(api);
            _game = new GameData(directory, _web);
            _wiki = new WikiData(directory, _web);
            _cache = new AccountCache(directory);
            _list = new AdviceListStore(directory);
            _overrides = overrides;
            _options = options;
            _useWiki = useWiki;
        }

        /// <summary>
        /// Blish HUD has given the module access to the account. Not so at character select after a fresh start: Blish HUD
        /// chooses the API key by the character's name.
        /// </summary>
        public bool CanRead => _account.CanRead;

        private volatile bool _adviceOnly;
        /// <summary>The refresh running now doesn't read the account, only what needs no API key.</summary>
        public bool AdviceOnly => _adviceOnly;

        /// <summary>What to tell the player when the account can't be read and there's no saved list either.</summary>
        public static string CantReadText => string.IsNullOrWhiteSpace(GameService.Gw2Mumble.PlayerCharacter.Name)
            ? "Enter the game with a character first: Blish HUD can't tell which API key to use before that, and there are no saved items yet."
            : "Add an API key with the account, characters and inventories permissions in Blish HUD's settings (API Keys), and allow Inventory Cleanup to use it.";

        /// <summary>The item's English wiki page, if the wiki data has it.</summary>
        public string WikiPageOf(int itemId) => _wikiItems.TryGetValue(itemId, out var wiki) ? wiki.Page : null;

        /// <summary>
        /// Shows the list saved by the last session, with the item details already cached, until the first load is
        /// done. Does nothing once something has been loaded.
        /// </summary>
        public Task LoadSavedAsync() => RunAsync(async ct =>
        {
            if (_current != null) return;
            var account = _cache.Load();
            if (account == null) return;
            var ids = ItemIds(account, account.Everywhere.SelectMany(p => p.Slots));
            var result = new CleanupResult
            {
                Account = account, FromCache = true, Items = _game.CachedItems(ids, LanguageCode()),
                SavedAdvice = account.AllSlots.Any(s => s.Verdict != null),
            };
            Logger.Info($"Showing the saved list of {account.AllSlots.Count(s => !s.IsEmpty):N0} items from {account.LoadedUtc.ToLocalTime():g}"
                        + $"{(result.SavedAdvice ? ", with its advice," : "")} until the API answers.");
            // Its verdicts came with it, already in its slots.
            await PublishAsync(result, null, ct);
        });

        /// <summary>
        /// Reads everything again. Does nothing if a load is already running, unless <paramref name="wait"/>, when it
        /// runs once that's done (a setting that changes what's fetched). While the account can't be read, only the advice
        /// for the items already listed is refreshed, from what needs no API key.
        /// </summary>
        public Task RefreshAsync(bool wait = false) => RunAsync(LoadAllAsync, wait, fetching: "Reading your items from the GW2 API…");

        /// <summary>Reads one character's bags again (after the player moved things), keeping the rest.</summary>
        public Task RefreshCharacterAsync(string name) =>
            RunAsync(ct => LoadCharacterAsync(name, ct), fetching: $"Reading {name}'s bags from the GW2 API…");

        /// <summary>
        /// Reads the bank and material storage again, and the character's bags with them if <paramref name="name"/> is
        /// given (the vault shows both), keeping the rest.
        /// </summary>
        public Task RefreshVaultAsync(string name) =>
            RunAsync(ct => LoadVaultAsync(name, ct), fetching: "Reading your bank and material storage from the GW2 API…");

        /// <summary>Works out the advice again from the data already fetched, after a setting or chosen advice changed.</summary>
        public Task ReadviseAsync() => RunAsync(async ct =>
        {
            var current = _current;
            // The saved list as the last session left it has no prices or game data loaded to advise from.
            if (current == null || current.FromCache && current.AdvisedUtc == null) return;
            var options = _options();
            if (options.RefineAbove < _recipesFor)
            {
                // More materials may be worth refining now: their recipes and the refined items' prices are needed.
                await FillAsync(new CleanupResult
                {
                    Account = current.Account, FromCache = current.FromCache, SavedAdvice = current.SavedAdvice, AdvisedUtc = current.AdvisedUtc,
                }, options, LanguageCode(), ct, quiet: true);
                return;
            }
            var verdicts = Advise(current.Account, current.Items, current.Prices, options);
            var result = current.Copy();
            _cache.Save(result.Account, verdicts);
            await PublishAsync(result, verdicts, ct);
        }, wait: true);

        /// <param name="fetching">For a run that reads the GW2 API, what it's doing (see <see cref="FetchMessage"/>).</param>
        private async Task RunAsync(Func<CancellationToken, Task> load, bool wait = false, string fetching = null)
        {
            var ct = ModuleLifetime.Token;
            try
            {
                if (!await _one.WaitAsync(wait ? Timeout.Infinite : 0, ct).ConfigureAwait(false)) return;
            }
            catch (OperationCanceledException)
            {
                return; // unloading
            }
            _loading = true;
            _fetchStatus = null;
            _fetching = fetching;
            RaiseStatusChanged();
            try
            {
                // Always off the caller's thread, which is often the update thread: the cache files are read first thing.
                await Task.Run(() => load(ct), ct).ConfigureAwait(false);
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
                _loading = false;
                _fetching = null;
                _one.Release();
                RaiseStatusChanged();
            }
        }

        private async Task LoadAllAsync(CancellationToken ct)
        {
            if (!_account.CanRead)
            {
                if (_current == null)
                {
                    Logger.Info("Not loading: the API key doesn't give the account, characters and inventories permissions yet.");
                    SetStatus(CantReadText);
                    return;
                }
                _adviceOnly = true;
                try
                {
                    await RefreshAdviceAsync(_current, ct);
                }
                finally
                {
                    _adviceOnly = false;
                }
                return;
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            string language = LanguageCode();
            var options = _options();

            // The game data and the account together: the account only needs the material categories, to lay out
            // material storage.
            SetStatus("Getting game data and reading your characters, bank and material storage…");
            var staticTask = _game.StaticAsync(language, ct);
            async Task<List<MaterialCategory>> Categories() => (await staticTask).Materials;
            var accountTask = _account.LoadAsync(Categories(), ct);
            _static = await staticTask;
            bool haveCollections = _game.HasCollections(language);
            if (haveCollections) _static.Collections = await _game.CollectionsAsync(language, ct);
            var account = await accountTask;
            Logger.Info($"Read {account.Places.Count} places ({account.AllSlots.Count(s => !s.IsEmpty):N0} items) after {watch.Elapsed.TotalSeconds:F1} s; unlocks {(account.HasUnlocks ? "read" : "not allowed")}, progression {(account.HasProgression ? "read" : "not allowed")}.");

            var shown = _current;
            if (shown != null && shown.FromCache && shown.Account.AccountName != null && account.AccountName != null
                && shown.Account.AccountName != account.AccountName)
            {
                Logger.Info("The saved list is another account's; it's replaced by this one's.");
                _cache.Delete();
            }

            var result = new CleanupResult { Account = account };
            await FillAsync(result, options, language, ct);
            Logger.Info($"Advice ready after {watch.Elapsed.TotalSeconds:F1} s.");

            // Collections need every achievement read, which takes a minute the first time: the advice is shown without
            // them first, then worked out again.
            if (!haveCollections && account.HasProgression)
            {
                SetStatus("Reading collections from every achievement (the first time only, about a minute)…");
                var withCollections = result.Copy();
                Dictionary<Slot, Verdict> verdicts = null;
                try
                {
                    _static.Collections = await _game.CollectionsAsync(language, ct);
                    verdicts = Advise(account, result.Items, result.Prices, options);
                    _cache.Save(account, verdicts);
                    Logger.Info($"Advice with collections ready after {watch.Elapsed.TotalSeconds:F1} s.");
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    Logger.Warn(ex, "Couldn't read the collections.");
                    withCollections.Problems.Add("Collections couldn't be read, so advice on collection items is missing; Refresh to try again.");
                }
                await PublishAsync(withCollections, verdicts, ct);
                SetStatus("");
            }
        }

        /// <summary>
        /// Works out the advice for the items already listed again, from fresh prices, item details, recipes, collections
        /// and wiki data, none of which need an API key. The items, unlocks and progress stay as they were last read.
        /// </summary>
        private async Task RefreshAdviceAsync(CleanupResult current, CancellationToken ct)
        {
            Logger.Info("The account can't be read now; refreshing only the advice for the items already listed.");
            string language = LanguageCode();
            SetStatus("Refreshing the advice for your saved items…");
            var data = await _game.StaticAsync(language, ct);
            // Before advising, not after: without them, collection items would lose the advice they have.
            if (_game.HasCollections(language) || current.Account.HasProgression)
            {
                if (!_game.HasCollections(language)) SetStatus("Reading collections from every achievement (about a minute)…");
                data.Collections = await _game.CollectionsAsync(language, ct);
            }
            _static = data;
            await FillAsync(new CleanupResult
            {
                Account = current.Account, FromCache = current.FromCache, SavedAdvice = true, AdvisedUtc = DateTime.UtcNow,
            }, _options(), language, ct);
        }

        private async Task LoadCharacterAsync(string name, CancellationToken ct)
        {
            var current = _current;
            if (current == null || current.FromCache || string.IsNullOrEmpty(name) || !_account.CanRead) return;
            var place = await _account.LoadCharacterAsync(name, ct);
            if (place == null) return;
            place.Profession = place.Profession ?? current.Character(name)?.Profession;
            // A copy of the account with this character's new bags, so what's shown never changes halfway.
            var result = new CleanupResult { Account = current.Account.WithCharacter(place) };
            await FillAsync(result, _options(), LanguageCode(), ct, quiet: true);
        }

        private async Task LoadVaultAsync(string name, CancellationToken ct)
        {
            var current = _current;
            var categories = _static?.Materials;
            if (current == null || current.FromCache || categories == null || !_account.CanRead) return;
            var characterTask = string.IsNullOrEmpty(name) ? Task.FromResult<Place>(null) : _account.LoadCharacterAsync(name, ct);
            var vault = await _account.LoadVaultAsync(categories, ct);
            var character = await characterTask;
            if (vault == null && character == null) return;
            var account = current.Account;
            if (character != null)
            {
                character.Profession = character.Profession ?? current.Character(name)?.Profession;
                account = account.WithCharacter(character);
            }
            if (vault != null) account = account.WithPlaces(vault.Value.bank, vault.Value.materials);
            await FillAsync(new CleanupResult { Account = account }, _options(), LanguageCode(), ct, quiet: true);
        }

        // ---- Filling a result ----

        /// <summary>
        /// Fetches the items, prices, recipes and wiki data the account's slots need, advises, saves the list (with its
        /// advice, so the next session's Display in Inventory has it at once) and publishes it.
        /// </summary>
        private async Task FillAsync(CleanupResult result, AdviceOptions options, string language, CancellationToken ct, bool quiet = false)
        {
            var account = result.Account;
            bool useWiki = _useWiki();
            _wikiUsed = useWiki;
            if (!useWiki) _wikiItems = new Dictionary<int, WikiItem>();
            var slots = account.AllSlots.Where(s => !s.IsEmpty).ToList();
            // Searched-only places (equipment, Legendary Armory, Trading Post) need their items' details too, not advice.
            var ids = ItemIds(account, slots.Concat(account.SearchOnly.SelectMany(p => p.Slots)));

            if (!quiet) SetStatus($"Getting details of {ids.Count:N0} items…");
            var items = await _game.ItemsAsync(ids, language, ct);
            var materials = new HashSet<int>(_static.Materials.SelectMany(c => c.Items ?? new List<int>()));

            bool wikiOk = !useWiki || await FetchWikiAsync(slots, items, materials, ct, quiet);
            await FetchRecipesAsync(slots, items, materials, options, wikiOk, ct, quiet);

            // Refined outputs and their other ingredients, and what gear salvages into, for names, icons and prices.
            var extra = _recipes.Values.SelectMany(r => r).Where(r => r.IsRefinement)
                .SelectMany(r => new[] { r.OutputItemId }.Concat((r.Ingredients ?? new List<Ingredient>()).Select(i => i.Id)))
                .Concat(SalvageMaterialIds(useWiki))
                .Concat(WikiSalvageIds())
                // The built-in list's gobblers and what they take, for their names in the game's language.
                .Concat(_list.Current().ItemIds())
                .Where(id => id > 0 && !items.ContainsKey(id)).Distinct().ToList();
            if (extra.Count > 0)
                foreach (var entry in await _game.ItemsAsync(extra, language, ct)) items[entry.Key] = entry.Value;

            if (!quiet) SetStatus("Getting Trading Post prices…");
            var priceIds = new HashSet<int>(items.Values.Where(i => !i.AlwaysBound).Select(i => i.Id)
                .Concat(SalvageMaterialIds(useWiki)).Concat(WikiSalvageIds())) { Advisor.Ectoplasm };
            result.Prices = await _game.PricesAsync(priceIds, ct);
            result.Items = items;

            var verdicts = Advise(account, items, result.Prices, options);
            AddProblems(result, useWiki, wikiOk);
            _cache.Save(account, verdicts);
            await PublishAsync(result, verdicts, ct);
            SetStatus("");
        }

        /// <summary>The ids whose details are needed: the slots' items, their upgrades and infusions, and bags' own icons.</summary>
        private static HashSet<int> ItemIds(AccountSnapshot account, IEnumerable<Slot> slots)
        {
            var ids = new HashSet<int>(slots.Where(s => !s.IsEmpty).SelectMany(s => new[] { s.ItemId }.Concat(s.UpgradeIds)));
            foreach (var section in account.Everywhere.SelectMany(p => p.Sections).Where(s => s.IconItemId > 0)) ids.Add(section.IconItemId);
            return ids;
        }

        /// <summary>
        /// The wiki: salvage, collections, festivals for everything outside material storage; recipe uses for what might
        /// be sold or thrown away; contents of containers. False if it couldn't be reached.
        /// </summary>
        private async Task<bool> FetchWikiAsync(List<Slot> slots, Dictionary<int, ItemInfo> items, HashSet<int> materials, CancellationToken ct, bool quiet)
        {
            if (!quiet) SetStatus("Asking the wiki about your items…");
            var outside = new HashSet<int>(slots.Where(s => s.Place.Kind != PlaceKind.Materials).Select(s => s.ItemId));
            // Also rare and exotic gear (kept rather than salvaged when it's an ingredient) and bound materials (what to do
            // with more than material storage holds).
            var usedInFor = new HashSet<int>(outside.Where(id => items.TryGetValue(id, out var i) && i.Type != "Container"
                && (!i.IsEquipment && !materials.Contains(id)
                    || i.IsEquipment && (i.Rarity == "Rare" || i.Rarity == "Exotic")
                    || materials.Contains(id) && i.AlwaysBound)));
            var contentsFor = new HashSet<int>(outside.Where(id => items.TryGetValue(id, out var i) && i.Type == "Container"));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            _wikiItems = await _wiki.ItemsAsync(outside, usedInFor, contentsFor, ct);
            bool ok = !_wiki.Unreachable;
            if (!quiet) Logger.Info($"Wiki data for {outside.Count:N0} items in {watch.Elapsed.TotalSeconds:F1} s{(ok ? "" : " (the wiki couldn't be reached)")}.");
            return ok;
        }

        /// <summary>
        /// Crafting recipes: for refining what there's a lot of; and, without the wiki, to know what's used in crafting
        /// before advising to sell or throw it away.
        /// </summary>
        private async Task FetchRecipesAsync(List<Slot> slots, Dictionary<int, ItemInfo> items, HashSet<int> materials,
            AdviceOptions options, bool wikiOk, CancellationToken ct, bool quiet)
        {
            var totals = slots.GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.Sum(s => s.Count));
            var recipeFor = new HashSet<int>(totals.Where(t => t.Value >= options.RefineAbove).Select(t => t.Key));
            if (!wikiOk)
                foreach (var slot in slots.Where(s => s.Place.Kind != PlaceKind.Materials))
                    if (items.TryGetValue(slot.ItemId, out var item) && !item.IsEquipment && !materials.Contains(item.Id)) recipeFor.Add(item.Id);
            if (!quiet && recipeFor.Count > 0) SetStatus("Looking up recipes…");
            _recipes = await _game.RecipesUsingAsync(recipeFor, ct);
            _recipesFor = options.RefineAbove;
        }

        /// <summary>What the status line says the data couldn't tell.</summary>
        private void AddProblems(CleanupResult result, bool useWiki, bool wikiOk)
        {
            var account = result.Account;
            if (account.FailedCharacters.Count > 0)
                result.Problems.Add($"Couldn't read {string.Join(", ", account.FailedCharacters)}'s bags; Refresh to try again.");
            if (!account.HasUnlocks) result.Problems.Add("Allow the unlocks permission to check unlock items.");
            else if (account.Unlocks.Failed.Count > 0) result.Problems.Add($"Couldn't read your {string.Join(", ", account.Unlocks.Failed)}.");
            if (!account.HasProgression) result.Problems.Add("Allow the progression permission to check collection items.");
            if (!account.HasTradingPost) result.Problems.Add("Allow the tradingpost permission to search your Trading Post orders.");
            if (useWiki && !wikiOk) result.Problems.Add("The wiki couldn't be reached, so some advice is missing.");
        }

        /// <summary>The materials ordinary gear salvages into, from the wiki's salvage rules; none without the wiki.</summary>
        private IEnumerable<int> SalvageMaterialIds(bool useWiki) =>
            useWiki && _wiki.Salvage != null ? _wiki.Salvage.Materials.Select(r => r.Id) : Enumerable.Empty<int>();

        /// <summary>
        /// The materials the wiki says the account's items salvage into, what its containers always give, and Glob of
        /// Dark Matter, by their pages' game ids.
        /// </summary>
        private IEnumerable<int> WikiSalvageIds() =>
            _wikiItems.Values.Where(w => w.SalvagesInto != null).SelectMany(w => w.SalvagesInto)
                .Concat(_wikiItems.Values.Where(w => w.ContentParts != null).SelectMany(w => w.ContentParts).Where(c => c.Guaranteed).Select(c => c.Page))
                .Concat(new[] { WikiData.DarkMatterPage })
                .Select(_wiki.IdOfPage).Where(id => id > 0);

        private Dictionary<Slot, Verdict> Advise(AccountSnapshot account, Dictionary<int, ItemInfo> items, Dictionary<int, Price> prices, AdviceOptions options) =>
            Advisor.Advise(new AdviceInput
            {
                Account = account,
                Items = items,
                Prices = prices,
                Static = _static ?? new StaticData(),
                Recipes = _recipes,
                Wiki = _wikiItems,
                WikiPageId = _wiki.IdOfPage,
                Salvage = _wikiUsed ? _wiki.Salvage : null,
                Festivals = _wikiUsed ? _wiki.Festivals : null,
                Overrides = _overrides,
                List = _list.Current(),
                Options = options,
            });

        // ---- Publishing ----

        /// <summary>
        /// Makes the result <see cref="Current"/> on the update thread, first putting the verdicts in its slots (null:
        /// they're there already), so nothing shown ever has half its advice; returns once that's done.
        /// </summary>
        private async Task PublishAsync(CleanupResult result, Dictionary<Slot, Verdict> verdicts, CancellationToken ct)
        {
            result.Version = Interlocked.Increment(ref _version);
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            GameService.Overlay.QueueMainThreadUpdate(_ =>
            {
                try
                {
                    if (ModuleLifetime.Ended) return;
                    if (verdicts != null) Advisor.Apply(result.Account, verdicts);
                    _current = result;
                    ResultChanged?.Invoke();
                }
                finally
                {
                    done.TrySetResult(true);
                }
            });
            using (ct.Register(() => done.TrySetCanceled()))
                await done.Task.ConfigureAwait(false);
        }

        private void SetStatus(string status)
        {
            _status = status ?? "";
            _fetchStatus = _status;
            RaiseStatusChanged();
        }

        private void RaiseStatusChanged() => GameService.Overlay.QueueMainThreadUpdate(_ =>
        {
            if (!ModuleLifetime.Ended) StatusChanged?.Invoke();
        });

        /// <summary>Blish HUD's language as the API's code; the API has no Korean, so English stands in.</summary>
        public static string LanguageCode() => GameService.Overlay.UserLocale.Value switch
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
            // A load still running (it stops soon, cancelled by the module's unloading) may be using it.
            if (_one.Wait(0)) _web.Dispose();
            else _ = Task.Run(async () =>
            {
                await _one.WaitAsync(TimeSpan.FromSeconds(30));
                _web.Dispose();
            });
        }
    }
}
