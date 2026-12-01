using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        private const string File = "cache-wiki.json";
        private const int CacheVersion = 1;
        private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);
        // Game ids or pages per query: the wiki refuses queries with more than about a dozen conditions.
        private const int Batch = 10;
        // Pages per recipe-use query: Has ingredient is a record, so each page is a subquery, and the wiki refuses more
        // than a few of those in one query.
        private const int UsesBatch = 4;

        private readonly string _path;
        private readonly RateLimitedHttp _web;
        private CacheFile _cache;

        /// <summary>The last fetch failed (the wiki couldn't be reached); the advice says so.</summary>
        public bool Unreachable { get; private set; }

        public WikiData(string directory, RateLimitedHttp web)
        {
            _path = Path.Combine(directory, File);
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
        }

        /// <param name="usedInFor">The items to also look up recipe uses for (those the advice might say to throw away).</param>
        /// <param name="contentsFor">The containers to also look up contents for.</param>
        public async Task<Dictionary<int, WikiItem>> ItemsAsync(IEnumerable<int> ids, ISet<int> usedInFor, ISet<int> contentsFor, CancellationToken ct)
        {
            LoadCache();
            Unreachable = false;
            var wanted = ids.Where(id => id > 0).Distinct().ToList();
            try
            {
                var missing = wanted.Where(id => !_cache.Items.ContainsKey(id)).ToList();
                foreach (var batch in Batches(missing)) await FetchPropertiesAsync(batch, ct);

                // Recipe uses and contents are looked up by page, once per item.
                var needUses = wanted.Where(id => usedInFor.Contains(id) && _cache.Items.TryGetValue(id, out var w) && w.Page != null && w.UsedIn == null)
                    .Select(id => _cache.Items[id]).ToList();
                foreach (var batch in Batches(needUses, UsesBatch)) await OneBatchAsync(() => FetchUsesAsync(batch, ct), batch.Count, "recipe uses");

                var needContents = wanted.Where(id => contentsFor.Contains(id) && _cache.Items.TryGetValue(id, out var w) && w.Page != null && w.Contents == null)
                    .Select(id => _cache.Items[id]).ToList();
                foreach (var batch in Batches(needContents, UsesBatch)) await OneBatchAsync(() => FetchContentsAsync(batch, ct), batch.Count, "contents");

                // The game ids of what salvaging gives, to price it.
                var materialPages = wanted.Select(id => _cache.Items.TryGetValue(id, out var w) ? w : null)
                    .Where(w => w?.SalvagesInto != null).SelectMany(w => w.SalvagesInto)
                    .Distinct().Where(p => !_cache.PageIds.ContainsKey(p)).ToList();
                foreach (var batch in Batches(materialPages)) await FetchPageIdsAsync(batch, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // The wiki only adds detail; what was fetched is still used.
                Logger.Warn(ex, "Couldn't get item data from the wiki; advising from the API alone.");
                Unreachable = true;
            }
            SaveCache();

            var result = new Dictionary<int, WikiItem>();
            foreach (int id in wanted)
                if (_cache.Items.TryGetValue(id, out var item) && item.Page != null) result[id] = item;
            return result;
        }

        /// <summary>A material page's game id, for pricing salvage results; 0 if unknown.</summary>
        public int IdOfPage(string page) => _cache != null && page != null && _cache.PageIds.TryGetValue(page, out int id) ? id : 0;

        private async Task FetchPropertiesAsync(List<int> ids, CancellationToken ct)
        {
            var response = await _web.AskWikiAsync(
                $"[[Has context::Item]][[Has game id::{string.Join("||", ids)}]]" +
                "|?Has game id|?Salvages into|?Has salvage type|?Is part of collection|?Is for seasonal event|?Is historical|limit=100", ct);
            foreach (int id in ids) _cache.Items[id] = new WikiItem(); // no page, unless found below
            foreach (var (page, printouts) in Results(response))
            {
                foreach (int id in Numbers(printouts["Has game id"]))
                {
                    if (!ids.Contains(id) || _cache.Items[id].Page != null) continue; // the first page for an id wins
                    string seasonal = Texts(printouts["Is for seasonal event"]).FirstOrDefault();
                    _cache.Items[id] = new WikiItem
                    {
                        Page = page,
                        SalvagesInto = NullIfEmpty(PageNames(printouts["Salvages into"])),
                        SalvageType = Texts(printouts["Has salvage type"]).FirstOrDefault(),
                        Collections = NullIfEmpty(PageNames(printouts["Is part of collection"])),
                        SeasonalEvent = seasonal == null || seasonal == "None" ? null : seasonal,
                        Historical = Texts(printouts["Is historical"]).FirstOrDefault() == "t",
                    };
                }
            }
        }

        private async Task FetchUsesAsync(List<WikiItem> items, CancellationToken ct)
        {
            var byPage = items.ToDictionary(i => i.Page, StringComparer.OrdinalIgnoreCase);
            foreach (var item in items) item.UsedIn = new List<string>();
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
                    string use = $"{type}: {output}";
                    if (used.UsedIn.Count < 20 && !used.UsedIn.Contains(use)) used.UsedIn.Add(use);
                }
            }
        }

        private async Task FetchContentsAsync(List<WikiItem> items, CancellationToken ct)
        {
            var byPage = items.ToDictionary(i => i.Page, StringComparer.OrdinalIgnoreCase);
            foreach (var item in items) item.Contents = new List<string>();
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
                if (container.Contents.Count < 30) container.Contents.Add(line);
            }
        }

        private async Task FetchPageIdsAsync(List<string> pages, CancellationToken ct)
        {
            foreach (string page in pages) _cache.PageIds[page] = 0;
            var response = await _web.AskWikiAsync($"[[{string.Join("||", pages)}]]|?Has game id|limit=50", ct);
            foreach (var (page, printouts) in Results(response))
            {
                int id = Numbers(printouts["Has game id"]).FirstOrDefault();
                if (id > 0) _cache.PageIds[page] = id;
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

        private static IEnumerable<string> Texts(JToken values) =>
            (values as JArray)?.Select(v => v.Type == JTokenType.Object ? v["fulltext"]?.Value<string>() : v.ToString()).Where(s => !string.IsNullOrEmpty(s))
            ?? Enumerable.Empty<string>();

        private static IEnumerable<int> Numbers(JToken values) =>
            (values as JArray)?.Select(v => int.TryParse(v.ToString(), out int n) ? n : 0).Where(n => n > 0) ?? Enumerable.Empty<int>();

        private static List<string> NullIfEmpty(List<string> list) => list.Count == 0 ? null : list;

        private static IEnumerable<List<T>> Batches<T>(List<T> items, int size = Batch)
        {
            for (int start = 0; start < items.Count; start += size) yield return items.Skip(start).Take(size).ToList();
        }

        /// <summary>
        /// One query of extra detail: if the wiki refuses it (too complex), only that batch goes without, rather than the
        /// rest of the wiki's data. Network failures still stop the lot.
        /// </summary>
        private static async Task OneBatchAsync(Func<Task> query, int count, string what)
        {
            try
            {
                await query();
            }
            catch (InvalidOperationException ex)
            {
                Logger.Debug(ex, $"The wiki refused a query for the {what} of {count} items; going without them.");
            }
        }

        // ---- Cache file ----

        private void LoadCache()
        {
            if (_cache != null && DateTime.UtcNow - _cache.SavedUtc <= MaxAge) return;
            _cache = null;
            try
            {
                if (System.IO.File.Exists(_path))
                {
                    var file = JsonConvert.DeserializeObject<CacheFile>(System.IO.File.ReadAllText(_path));
                    if (file?.Items != null && file.Version == CacheVersion && DateTime.UtcNow - file.SavedUtc <= MaxAge) _cache = file;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't read {File}; fetching it again.");
            }
            _cache = _cache ?? new CacheFile { Version = CacheVersion, SavedUtc = DateTime.UtcNow };
        }

        private void SaveCache()
        {
            string temp = _path + ".tmp";
            try
            {
                System.IO.File.WriteAllText(temp, JsonConvert.SerializeObject(_cache, new JsonSerializerSettings
                {
                    NullValueHandling = NullValueHandling.Ignore,
                    DefaultValueHandling = DefaultValueHandling.Ignore,
                }));
                if (System.IO.File.Exists(_path)) System.IO.File.Delete(_path);
                System.IO.File.Move(temp, _path);
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't save {File}.");
                Blocked.Check(ex, _path);
            }
        }
    }
}
