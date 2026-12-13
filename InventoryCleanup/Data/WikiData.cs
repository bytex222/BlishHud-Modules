using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Blish_HUD;
using Bytex.ModuleShared;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bytex.InventoryCleanup.Data
{
    /// <summary>
    /// What the official wiki's structured data (Semantic MediaWiki) knows about items that the API doesn't: what
    /// salvaging gives, collections, festivals, whether it can still be got, Mystic Forge and Homestead recipes that use
    /// it, and what a container holds. Asked by game id, a few at a time, and kept in a cache file for a week. Only
    /// adds detail: if the wiki can't be reached, the advice is made from the API alone.
    /// </summary>
    internal sealed class WikiData
    {
        private static readonly Logger Logger = Logger.GetLogger<WikiData>();
        private const string FileName = "cache-wiki.json";
        // 3: every salvage type, and containers' contents by page.
        private const int CacheVersion = 3;
        private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);
        // Game ids or pages per query: the wiki refuses queries with more than about a dozen conditions.
        private const int Batch = 10;
        // Pages per recipe-use query: Has ingredient is a record, so each page is a subquery, and the wiki refuses more
        // than a few of those in one query.
        private const int UsesBatch = 4;

        // Kept per item: recipe uses and container contents (the tooltip shows a few).
        private const int MaxUses = 20, MaxContents = 30;
        // Kept per item: the vendors that take it in exchange (the tooltip names them).
        private const int MaxVendors = 3;
        // Kept per vendor: the offers that take the item (the tooltip names a couple).
        private const int MaxOffers = 3;

        private readonly string _path;
        private readonly RateLimitedHttp _web;
        private CacheFile _cache;
        // Something was fetched since the cache file was last saved (or the file is new).
        private bool _changed;

        /// <summary>The last fetch failed (the wiki couldn't be reached); the advice says so.</summary>
        public bool Unreachable { get; private set; }

        public WikiData(string directory, RateLimitedHttp web)
        {
            _path = Path.Combine(directory, FileName);
            _web = web;
        }

        private sealed class CacheFile
        {
            public int Version { get; set; }
            public DateTime SavedUtc { get; set; }
            /// <summary>By game id; an entry with no page means the wiki has no page for it.</summary>
            public Dictionary<int, WikiItem> Items { get; set; } = new Dictionary<int, WikiItem>();
            /// <summary>Material pages (salvage results) to their game ids; 0 if unknown.</summary>
            public Dictionary<string, int> PageIds { get; set; } = new Dictionary<string, int>();
            /// <summary>What ordinary gear salvages into; null until fetched.</summary>
            public SalvageRules Salvage { get; set; }
            /// <summary>The festivals from two months ago on, with their dates; null until fetched.</summary>
            public List<Festival> Festivals { get; set; }
        }

        /// <summary>What ordinary gear salvages into, by kind and level; null if the wiki hasn't said yet.</summary>
        public SalvageRules Salvage => _cache?.Salvage;

        /// <summary>The festivals the wiki's release calendar lists from two months ago on; null if it hasn't said yet.</summary>
        public List<Festival> Festivals => _cache?.Festivals;

        /// <param name="usedInFor">The items to also look up recipe uses for (those the advice might say to throw away).</param>
        /// <param name="contentsFor">The containers to also look up contents for.</param>
        public async Task<Dictionary<int, WikiItem>> ItemsAsync(IEnumerable<int> ids, ISet<int> usedInFor, ISet<int> contentsFor, CancellationToken ct)
        {
            LoadCache();
            Unreachable = false;
            var wanted = ids.Where(id => id > 0).Distinct().ToList();
            try
            {
                // Batches go out together; RateLimitedHttp keeps it to a couple at a time for the wiki.
                var missing = wanted.Where(id => !_cache.Items.ContainsKey(id)).ToList();
                await Task.WhenAll(Batches(missing).Select(batch => FetchPropertiesAsync(batch, ct)));

                // Recipe uses and contents are looked up by page, once per item.
                var needUses = wanted.Where(id => usedInFor.Contains(id) && _cache.Items.TryGetValue(id, out var w) && w.Page != null && w.UsedIn == null)
                    .Select(id => _cache.Items[id]).ToList();
                // Vendors that take it in exchange, for the same items as recipe uses (not gear, materials or containers).
                var needVendors = wanted.Where(id => usedInFor.Contains(id) && _cache.Items.TryGetValue(id, out var w) && w.Page != null && (w.ExchangedAt == null || w.Offers == null))
                    .Select(id => _cache.Items[id]).ToList();
                var needContents = wanted.Where(id => contentsFor.Contains(id) && _cache.Items.TryGetValue(id, out var w) && w.Page != null && (w.Contents == null || w.ContentParts == null))
                    .Select(id => _cache.Items[id]).ToList();
                // The game ids of what salvaging gives, to price it.
                var materialPages = wanted.Select(id => _cache.Items.TryGetValue(id, out var w) ? w : null)
                    .Where(w => w?.SalvagesInto != null).SelectMany(w => w.SalvagesInto)
                    .Concat(new[] { DarkMatterPage })
                    .Distinct().Where(p => !_cache.PageIds.ContainsKey(p)).ToList();

                var work = Batches(needUses, UsesBatch).Select(batch => OneBatchAsync(() => FetchUsesAsync(batch, ct), batch.Count, "recipe uses", () => batch.ForEach(i => i.UsedIn = new List<string>())))
                    .Concat(Batches(needContents, UsesBatch).Select(batch => OneBatchAsync(() => FetchContentsAsync(batch, ct), batch.Count, "contents", () => batch.ForEach(i => { i.Contents = new List<string>(); i.ContentParts = new List<ContentPart>(); }))))
                    .Concat(Batches(needVendors, UsesBatch).Select(batch => OneBatchAsync(() => FetchVendorsAsync(batch, ct), batch.Count, "vendors", () => batch.ForEach(i => { i.ExchangedAt = new List<string>(); i.Offers = new List<VendorOffers>(); }))))
                    .Concat(Batches(materialPages).Select(batch => FetchPageIdsAsync(batch, ct)))
                    .ToList();
                if (_cache.Salvage == null) work.Add(OneBatchAsync(() => FetchSalvageRulesAsync(ct), 1, "salvage rules"));
                if (_cache.Festivals == null) work.Add(OneBatchAsync(() => FetchFestivalsAsync(ct), 1, "festival dates"));
                await Task.WhenAll(work);

                // The game ids of what containers always give, to value it (known only once their contents are in).
                var contentPages = wanted.Where(contentsFor.Contains).Select(id => _cache.Items.TryGetValue(id, out var w) ? w : null)
                    .Where(w => w?.ContentParts != null).SelectMany(w => w.ContentParts).Where(c => c.Guaranteed).Select(c => c.Page)
                    .Distinct().Where(p => !_cache.PageIds.ContainsKey(p)).ToList();
                await Task.WhenAll(Batches(contentPages).Select(batch => FetchPageIdsAsync(batch, ct)));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // The wiki only adds detail; what was fetched is still used. What wasn't stays unknown, to be asked
                // again next time (each answer is only kept once it's been read whole).
                Logger.Warn(ex, "Couldn't get item data from the wiki; advising from the API alone.");
                Unreachable = true;
            }
            if (_changed) SaveCache();

            var result = new Dictionary<int, WikiItem>();
            foreach (int id in wanted)
                if (_cache.Items.TryGetValue(id, out var item) && item.Page != null) result[id] = item;
            return result;
        }

        /// <summary>A material page's game id, for pricing salvage results; 0 if unknown.</summary>
        public int IdOfPage(string page)
        {
            var cache = _cache;
            if (cache == null || page == null) return 0;
            lock (cache) return cache.PageIds.TryGetValue(page, out int id) ? id : 0;
        }

        private async Task FetchPropertiesAsync(List<int> ids, CancellationToken ct)
        {
            var response = await _web.AskWikiAsync(
                $"[[Has context::Item]][[Has game id::{string.Join("||", ids)}]]" +
                "|?Has game id|?Salvages into|?Has salvage type|?Is part of collection|?Is for seasonal event|?Is historical|limit=100", ct);
            var found = ids.ToDictionary(id => id, _ => new WikiItem()); // no page, unless found below
            foreach (var (page, printouts) in Results(response))
            {
                foreach (int id in Numbers(printouts["Has game id"]))
                {
                    if (!found.TryGetValue(id, out var already) || already.Page != null) continue; // the first page for an id wins
                    string seasonal = Texts(printouts["Is for seasonal event"]).FirstOrDefault();
                    found[id] = new WikiItem
                    {
                        Page = page,
                        SalvagesInto = NullIfEmpty(PageNames(printouts["Salvages into"])),
                        SalvageType = Texts(printouts["Has salvage type"]).FirstOrDefault(),
                        SalvageTypes = NullIfEmpty(Texts(printouts["Has salvage type"]).Distinct().ToList()),
                        Collections = NullIfEmpty(PageNames(printouts["Is part of collection"])),
                        SeasonalEvent = seasonal == null || seasonal == "None" ? null : seasonal,
                        Historical = Texts(printouts["Is historical"]).FirstOrDefault() == "t",
                    };
                }
            }
            // Bought with gems: never advised for deleting. Only adds detail, so a refused query goes without it.
            try
            {
                var gems = await _web.AskWikiAsync($"[[Category:Gem Store]][[Has game id::{string.Join("||", ids)}]]|?Has game id|limit=100", ct);
                foreach (var (_, printouts) in Results(gems))
                    foreach (int id in Numbers(printouts["Has game id"]))
                        if (found.TryGetValue(id, out var item) && item.Page != null) item.GemStore = true;
            }
            catch (InvalidOperationException ex)
            {
                Logger.Debug(ex, $"The wiki refused a query for the Gem Store items among {ids.Count} items; going without.");
            }
            Keep(() => { foreach (var entry in found) _cache.Items[entry.Key] = entry.Value; });
        }

        /// <summary>
        /// The vendors whose offers cost the item ("Has item cost" records naming it as the currency), and what those
        /// offers give ("Sells item", "Has item quantity") and cost besides.
        /// </summary>
        private async Task FetchVendorsAsync(List<WikiItem> items, CancellationToken ct)
        {
            var byPage = items.ToDictionary(i => i.Page, StringComparer.OrdinalIgnoreCase);
            var vendors = items.ToDictionary(i => i, _ => new List<string>());
            var offers = items.ToDictionary(i => i, _ => new List<VendorOffers>());
            var response = await _web.AskWikiAsync(
                $"[[Has item cost.Has item currency::{string.Join("||", items.Select(i => i.Page))}]]|?Has item cost|?Has vendor|?Sells item|?Has item quantity|limit=500", ct);
            foreach (var (_, printouts) in Results(response))
            {
                var names = PageNames(printouts["Has vendor"]).Select(v => v.Split('/')[0]).ToList();
                if (names.Count == 0) continue;
                string gives = PageNames(printouts["Sells item"]).FirstOrDefault();
                int givesCount = Numbers(printouts["Has item quantity"]).FirstOrDefault();
                var costs = (printouts["Has item cost"] as JArray ?? new JArray())
                    .Select(cost => (currency: cost["Has item currency"]?["item"]?.FirstOrDefault()?.Value<string>(),
                                     value: cost["Has item value"]?["item"]?.FirstOrDefault()?.Value<string>()))
                    .Where(c => c.currency != null).ToList();
                foreach (var (currency, value) in costs)
                {
                    if (!byPage.TryGetValue(currency, out var item)) continue;
                    var list = vendors[item];
                    foreach (string name in names)
                    {
                        if (!list.Contains(name))
                        {
                            if (list.Count >= MaxVendors) continue;
                            list.Add(name);
                        }
                        if (gives == null) continue;
                        var vendor = offers[item].FirstOrDefault(o => o.Vendor == name);
                        if (vendor == null) offers[item].Add(vendor = new VendorOffers { Vendor = name });
                        vendor.Count++;
                        if (vendor.First.Count >= MaxOffers) continue;
                        var others = costs.Where(c => !string.Equals(c.currency, currency, StringComparison.OrdinalIgnoreCase))
                            .Select(c => CostText(c.currency, c.value)).ToList();
                        vendor.First.Add(new ExchangeOffer
                        {
                            Gives = gives,
                            GivesCount = Math.Max(1, givesCount),
                            Takes = string.IsNullOrEmpty(value) ? "1" : value,
                            With = others.Count == 0 ? null : others,
                        });
                    }
                }
            }
            Keep(() =>
            {
                foreach (var entry in vendors) entry.Key.ExchangedAt = entry.Value;
                foreach (var entry in offers) entry.Key.Offers = entry.Value;
            });
        }

        /// <summary>"50 Lump of Mistonium"; coin as the game writes it ("1g 50s").</summary>
        private static string CostText(string currency, string value)
        {
            if (string.Equals(currency, "Coin", StringComparison.OrdinalIgnoreCase)
                && int.TryParse((value ?? "").Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int copper))
                return Advice.Advices.Coins(copper);
            return string.IsNullOrEmpty(value) ? currency : $"{value} {currency}";
        }

        private async Task FetchUsesAsync(List<WikiItem> items, CancellationToken ct)
        {
            var byPage = items.ToDictionary(i => i.Page, StringComparer.OrdinalIgnoreCase);
            var uses = items.ToDictionary(i => i, _ => new List<string>());
            var response = await _web.AskWikiAsync(
                $"[[Has ingredient::{string.Join("||", items.Select(i => i.Page))}]]|?Has ingredient|?Has recipe type|limit=500", ct);
            foreach (var (recipe, printouts) in Results(response))
            {
                // "Mithril Ingot#recipe1": the recipe's output is the page it's on.
                string output = recipe.Split('#')[0];
                string type = Texts(printouts["Has recipe type"]).FirstOrDefault() ?? "Recipe";
                foreach (var ingredient in printouts["Has ingredient"] as JArray ?? new JArray())
                {
                    string name = ingredient["Has ingredient name"]?["item"]?.FirstOrDefault()?["fulltext"]?.Value<string>();
                    if (name == null || !byPage.TryGetValue(name, out var used)) continue;
                    var list = uses[used];
                    string use = $"{type}: {output}";
                    if (list.Count < MaxUses && !list.Contains(use)) list.Add(use);
                }
            }
            Keep(() => { foreach (var entry in uses) entry.Key.UsedIn = entry.Value; });
        }

        private async Task FetchContentsAsync(List<WikiItem> items, CancellationToken ct)
        {
            var byPage = items.ToDictionary(i => i.Page, StringComparer.OrdinalIgnoreCase);
            var contents = items.ToDictionary(i => i, _ => new List<string>());
            var parts = items.ToDictionary(i => i, _ => new List<ContentPart>());
            var response = await _web.AskWikiAsync(
                $"[[-Has subobject::{string.Join("||", items.Select(i => i.Page))}]][[Contains item::+]]" +
                "|?Contains item|?Has contained item chance|?Has contained item quantity|limit=500", ct);
            foreach (var (subobject, printouts) in Results(response))
            {
                // "Trophy Shipment#contains1".
                if (!byPage.TryGetValue(subobject.Split('#')[0], out var container)) continue;
                string name = PageNames(printouts["Contains item"]).FirstOrDefault();
                if (name == null) continue;
                string quantity = Texts(printouts["Has contained item quantity"]).FirstOrDefault();
                string chance = Texts(printouts["Has contained item chance"]).FirstOrDefault();
                string line = (string.IsNullOrEmpty(quantity) || quantity == "1" ? "" : quantity + " ") + name
                              + (string.IsNullOrEmpty(chance) ? "" : $" ({chance.ToLowerInvariant()})");
                var list = contents[container];
                if (list.Count < MaxContents) list.Add(line);
                parts[container].Add(new ContentPart
                {
                    Page = name,
                    Quantity = AverageQuantity(quantity),
                    Guaranteed = string.Equals(chance, "Guaranteed", StringComparison.OrdinalIgnoreCase),
                });
            }
            Keep(() =>
            {
                foreach (var entry in contents) entry.Key.Contents = entry.Value;
                foreach (var entry in parts) entry.Key.ContentParts = entry.Value;
            });
        }

        private async Task FetchPageIdsAsync(List<string> pages, CancellationToken ct)
        {
            var response = await _web.AskWikiAsync($"[[{string.Join("||", pages)}]]|?Has game id|limit=50", ct);
            var ids = pages.ToDictionary(p => p, _ => 0); // 0: no id, so not asked again
            foreach (var (page, printouts) in Results(response))
            {
                int id = Numbers(printouts["Has game id"]).FirstOrDefault();
                if (id > 0) ids[page] = id;
            }
            Keep(() => { foreach (var entry in ids) _cache.PageIds[entry.Key] = entry.Value; });
        }

        /// <summary>Puts a whole answer in the cache: one at a time, as batches answer together.</summary>
        private void Keep(Action change)
        {
            lock (_cache)
            {
                change();
                _changed = true;
            }
        }
        // ---- What ordinary gear salvages into ----

        // The page whose "By item type" list says which weapons give logs and which ore.
        private const string SalvagePage = "Salvage";
        private static readonly string[] GearKinds = { "weapon", "light armor", "medium armor", "heavy armor", "back item", "trinket" };
        private static readonly Regex SalvagedFromSection = new Regex(@"===\s*Salvaged from\s*===(.*?)(?=\n==|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        private static readonly Regex LevelLine = new Regex(@"^\*.*?level\s+(\d+)\s*[-–]\s*(\d+)\s+(.+)$", RegexOptions.IgnoreCase);
        private static readonly Regex Link = new Regex(@"\[\[([^\]|]+)(?:\|[^\]]*)?\]\]");

        /// <summary>
        /// Reads every basic crafting material's "Salvaged from" lines (most gear pages don't say what they salvage into;
        /// the materials' pages say which levels of which gear give them), and the Salvage page's weapon list.
        /// </summary>
        private async Task FetchSalvageRulesAsync(CancellationToken ct)
        {
            var response = await _web.AskWikiAsync("[[Is in material storage section::Basic Crafting Materials]][[Has crafting tier::+]]|?Has game id|limit=200", ct);
            var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (page, printouts) in Results(response))
            {
                int id = Numbers(printouts["Has game id"]).FirstOrDefault();
                if (id > 0) ids[page] = id;
            }
            var rules = new SalvageRules();
            foreach (var batch in Batches(ids.Keys.Append(SalvagePage).ToList(), 40))
            {
                var answer = await _web.GetWikiAsync<JObject>(RateLimitedHttp.WikiApi
                    + "?action=query&prop=revisions&rvprop=content&rvslots=main&format=json&formatversion=2&titles="
                    + Uri.EscapeDataString(string.Join("|", batch)), ct);
                foreach (var page in answer?["query"]?["pages"] as JArray ?? new JArray())
                {
                    string title = page["title"]?.Value<string>();
                    string text = page["revisions"]?.FirstOrDefault()?["slots"]?["main"]?["content"]?.Value<string>();
                    if (title == null || text == null) continue;
                    if (title == SalvagePage) ReadWeaponRules(text, rules.Weapons);
                    else if (ids.TryGetValue(title, out int id)) rules.Materials.AddRange(ReadSalvagedFrom(title, id, text));
                }
            }
            Logger.Debug($"Salvage rules from the wiki: {rules.Materials.Count} materials, {rules.Weapons.Count} weapon types.");
            Keep(() => _cache.Salvage = rules);
        }

        /// <summary>
        /// The festivals (the release calendar's releases with an end date) that started from two months ago on, so the
        /// one running now and those coming within the cache's week are known.
        /// </summary>
        private async Task FetchFestivalsAsync(CancellationToken ct)
        {
            string since = DateTime.UtcNow.AddMonths(-2).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
            var response = await _web.AskWikiAsync(
                $"[[Has context::Release]][[Has end date::+]][[Has release date::>{since}]]|?Has release date|?Has end date|limit=50", ct);
            var festivals = new List<Festival>();
            foreach (var (page, printouts) in Results(response))
            {
                var start = Date(printouts["Has release date"]);
                var end = Date(printouts["Has end date"]);
                if (start != null && end != null) festivals.Add(new Festival { Name = page, Start = start.Value, End = end.Value });
            }
            Logger.Debug($"Festivals from the wiki: {string.Join(", ", festivals.Select(f => $"{f.Name} {f.Start:yyyy-MM-dd}–{f.End:yyyy-MM-dd}"))}.");
            Keep(() => _cache.Festivals = festivals);
        }

        /// <summary>A date property's first value (its Unix timestamp), UTC; null if it has none.</summary>
        private static DateTime? Date(JToken values)
        {
            var first = (values as JArray)?.FirstOrDefault();
            string stamp = first?.Type == JTokenType.Object ? first["timestamp"]?.ToString() : null;
            return long.TryParse(stamp, out long seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : (DateTime?)null;
        }

        /// <summary>"* Level 0-23 [[weapon]]s and [[heavy armor]]" under the page's Salvaged From heading.</summary>
        private static IEnumerable<SalvageRule> ReadSalvagedFrom(string page, int id, string text)
        {
            var section = SalvagedFromSection.Match(text);
            if (!section.Success) yield break;
            foreach (string line in section.Groups[1].Value.Split('\n'))
            {
                var match = LevelLine.Match(line.Trim());
                if (!match.Success) continue;
                string rest = match.Groups[3].Value.Replace("[[", "").Replace("]]", "").ToLowerInvariant();
                var kinds = GearKinds.Where(rest.Contains).ToList();
                if (kinds.Count > 0)
                    yield return new SalvageRule { Page = page, Id = id, MinLevel = int.Parse(match.Groups[1].Value), MaxLevel = int.Parse(match.Groups[2].Value), Kinds = kinds };
            }
        }

        /// <summary>"** Always produces log: [[focus]], [[longbow]], …", "Produces log or ore: …", "Always produces ore: …".</summary>
        private static void ReadWeaponRules(string text, Dictionary<string, string> weapons)
        {
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                int colon = line.IndexOf(':');
                if (!line.StartsWith("*") || colon < 0 || line.IndexOf("produce", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string head = line.Substring(0, colon).ToLowerInvariant();
                if (Link.IsMatch(head)) continue; // "[[Weapons]] can produce either ore … or logs, depending on weapon type:"
                bool log = head.Contains("log"), ore = head.Contains("ore");
                if (!log && !ore) continue;
                foreach (Match link in Link.Matches(line.Substring(colon)))
                    weapons[link.Groups[1].Value.Replace(" ", "").ToLowerInvariant()] = log && ore ? "both" : log ? "log" : "ore";
            }
        }

        // ---- Reading the answers ----

        private static IEnumerable<(string page, JToken printouts)> Results(JObject response)
        {
            if (response?["error"] != null) throw new InvalidOperationException($"The wiki refused the query: {response["error"]}");
            // An empty result is a JSON array rather than an object.
            if (!(response?["query"]?["results"] is JObject results)) yield break;
            foreach (var result in results.Properties())
                yield return (result.Name, result.Value["printouts"] ?? new JObject());
        }

        private static List<string> PageNames(JToken values) =>
            (values as JArray)?.Select(v => v["fulltext"]?.Value<string>()).Where(s => !string.IsNullOrEmpty(s)).ToList() ?? new List<string>();

        /// <summary>The wiki page of the account-bound material exotic gear also salvages into.</summary>
        public const string DarkMatterPage = "Glob of Dark Matter";

        /// <summary>A container's quantity as the wiki writes it ("5", "1-3", "1–3"), on average; 1 if it doesn't say.</summary>
        private static double AverageQuantity(string quantity)
        {
            if (string.IsNullOrWhiteSpace(quantity)) return 1;
            var numbers = quantity.Split(new[] { '-', '–', '—' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => double.TryParse(p.Trim().Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : (double?)null)
                .ToList();
            if (numbers.Count == 0 || numbers.Any(n => n == null)) return 1;
            return numbers.Average(n => n.Value);
        }

        private static IEnumerable<string> Texts(JToken values) =>
            (values as JArray)?.Select(v => v.Type == JTokenType.Object ? v["fulltext"]?.Value<string>() : v.ToString()).Where(s => !string.IsNullOrEmpty(s))
            ?? Enumerable.Empty<string>();

        private static IEnumerable<int> Numbers(JToken values) =>
            (values as JArray)?.Select(v => int.TryParse(v.ToString(), out int n) ? n : 0).Where(n => n > 0) ?? Enumerable.Empty<int>();

        private static List<string> NullIfEmpty(List<string> list) => list.Count == 0 ? null : list;

        private static IEnumerable<List<T>> Batches<T>(List<T> items, int size = Batch) => Chunks.Of(items, size);

        /// <summary>
        /// One query of extra detail: if the wiki refuses it (too complex), only that batch goes without, rather than the
        /// rest of the wiki's data. Network failures still stop the lot.
        /// </summary>
        /// <param name="refused">Marks the batch as done without the detail, so a query the wiki always refuses isn't
        /// asked again at every load.</param>
        private async Task OneBatchAsync(Func<Task> query, int count, string what, Action refused = null)
        {
            try
            {
                await query();
            }
            catch (InvalidOperationException ex)
            {
                Logger.Debug(ex, $"The wiki refused a query for the {what} of {count} items; going without them.");
                if (refused != null) Keep(refused);
            }
        }

        // ---- Cache file ----

        private void LoadCache()
        {
            if (_cache != null && DateTime.UtcNow - _cache.SavedUtc <= MaxAge) return;
            _cache = null;
            try
            {
                if (File.Exists(_path))
                {
                    var file = JsonConvert.DeserializeObject<CacheFile>(File.ReadAllText(_path));
                    if (file?.Items != null && file.Version == CacheVersion && DateTime.UtcNow - file.SavedUtc <= MaxAge) _cache = file;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't read {FileName}; fetching it again.");
            }
            if (_cache == null)
            {
                _cache = new CacheFile { Version = CacheVersion, SavedUtc = DateTime.UtcNow };
                _changed = true;
            }
        }

        private void SaveCache()
        {
            try
            {
                string text;
                lock (_cache) text = JsonConvert.SerializeObject(_cache, Json.Compact);
                FileWriter.WriteAtomic(_path, text);
                _changed = false;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't save {FileName}.");
                Blocked.Check(ex, _path);
            }
        }
    }
}
