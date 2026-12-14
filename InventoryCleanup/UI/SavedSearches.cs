using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Blish_HUD;
using Bytex.InventoryCleanup.Data;
using Bytex.ModuleShared;
using Newtonsoft.Json;

namespace Bytex.InventoryCleanup.UI
{
    /// <summary>A search kept in the window's list, with the item whose icon it shows.</summary>
    internal sealed class SavedSearch
    {
        [JsonProperty("id")] public string Id { get; set; } = Guid.NewGuid().ToString("N");
        [JsonProperty("query")] public SearchQuery Query { get; set; } = new SearchQuery();
        /// <summary>The item whose icon it's shown with; 0 for the magnifier.</summary>
        [JsonProperty("icon")] public int IconItemId { get; set; }
    }

    /// <summary>The saved searches, in the order saved, in <c>saved-searches.json</c>.</summary>
    internal sealed class SavedSearches
    {
        private static readonly Logger Logger = Logger.GetLogger<SavedSearches>();

        private readonly string _path;
        private readonly FileWriter _writer;
        private readonly List<SavedSearch> _list;

        public event Action Changed;

        public SavedSearches(string directory)
        {
            _path = Path.Combine(directory, "saved-searches.json");
            _writer = new FileWriter(_path);
            _list = Read();
        }

        public IReadOnlyList<SavedSearch> All => _list;

        public SavedSearch Find(string id) => _list.FirstOrDefault(s => s.Id == id);

        public SavedSearch Add(SearchQuery query)
        {
            var saved = new SavedSearch { Query = query.Clone() };
            _list.Add(saved);
            Save();
            return saved;
        }

        public void Remove(SavedSearch saved)
        {
            if (_list.Remove(saved)) Save();
        }

        /// <summary>Keeps a saved search's new query or icon.</summary>
        public void Update(SavedSearch saved)
        {
            if (_list.Contains(saved)) Save();
        }

        public void Flush() => _writer.Flush();

        private void Save()
        {
            _writer.Write(JsonConvert.SerializeObject(_list, Formatting.Indented));
            Changed?.Invoke();
        }

        private List<SavedSearch> Read()
        {
            try
            {
                if (!File.Exists(_path)) return new List<SavedSearch>();
                var list = JsonConvert.DeserializeObject<List<SavedSearch>>(File.ReadAllText(_path)) ?? new List<SavedSearch>();
                return list.Where(s => s?.Query != null).ToList();
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Couldn't read the saved searches.");
                return new List<SavedSearch>();
            }
        }
    }

    /// <summary>
    /// The websites a result's menu can open, from <c>external-links.json</c> (written with the defaults the first time,
    /// for the player to edit): each a name and an address in which @@name@@, @@chat@@ and @@id@@ are the item's name,
    /// chat code and id, as Item Search's.
    /// </summary>
    internal sealed class ExternalLinks
    {
        private static readonly Logger Logger = Logger.GetLogger<ExternalLinks>();

        internal sealed class Link
        {
            [JsonProperty("name")] public string Name { get; set; }
            [JsonProperty("url")] public string Url { get; set; }
        }

        private static readonly List<Link> Defaults = new List<Link>
        {
            // gw2efficiency has no page for an item; its calculator is the only one that takes an item's id.
            new Link { Name = "Open in gw2efficiency's Crafting Calculator", Url = "https://gw2efficiency.com/crafting/calculator/a~0!b~1!c~0!d~1-@@id@@" },
            new Link { Name = "Open on GW2BLTC", Url = "https://www.gw2bltc.com/en/item/@@id@@" },
            new Link { Name = "Open on GW2TP", Url = "https://www.gw2tp.com/item/@@id@@" },
        };

        // The file is looked at for changes at most this often, from the window's Update, never while a menu is built.
        private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(2);

        private readonly string _path;
        private volatile IReadOnlyList<Link> _links = Defaults;
        private DateTime _readTime;
        private DateTime _checkedAt = DateTime.MinValue;

        /// <summary>Reads the file, writing it with the defaults first if there's none. Call it off the update thread (LoadAsync).</summary>
        public ExternalLinks(string directory)
        {
            _path = Path.Combine(directory, "external-links.json");
            try
            {
                if (!File.Exists(_path)) FileWriter.WriteAtomic(_path, JsonConvert.SerializeObject(Defaults, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't write {Path.GetFileName(_path)}; using the default links.");
                Blocked.Check(ex, _path);
            }
            Read();
        }

        /// <summary>The links, as last read.</summary>
        public IReadOnlyList<Link> All => _links;

        /// <summary>Reads the file again if it changed since: at most every couple of seconds, so cheap to call each frame.</summary>
        public void CheckFile()
        {
            var now = DateTime.UtcNow;
            if (now - _checkedAt < CheckEvery) return;
            _checkedAt = now;
            _ = System.Threading.Tasks.Task.Run(Read);
        }

        private void Read()
        {
            try
            {
                if (!File.Exists(_path)) return;
                var written = File.GetLastWriteTimeUtc(_path);
                if (written == _readTime) return;
                _links = (JsonConvert.DeserializeObject<List<Link>>(File.ReadAllText(_path)) ?? new List<Link>())
                    .Where(l => !string.IsNullOrWhiteSpace(l?.Name) && !string.IsNullOrWhiteSpace(l.Url)).ToList();
                _readTime = written;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't read {Path.GetFileName(_path)}; keeping the links as they were.");
                Blocked.Check(ex, _path);
                _readTime = DateTime.MaxValue; // not warned again until the file changes
            }
        }
        public static void Open(Link link, ItemInfo item)
        {
            string url = link.Url
                .Replace("@@name@@", Uri.EscapeDataString(item.Name ?? ""))
                .Replace("@@chat@@", Uri.EscapeDataString(item.ChatLink ?? ""))
                .Replace("@@id@@", item.Id.ToString());
            // Only web addresses: Process.Start would run anything else the file names.
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            {
                Notify.Warning(InventoryCleanupModule.ModuleName, "That link isn't a web address.");
                Logger.Warn($"Not opening {url}: external-links.json may only list http and https addresses.");
                return;
            }
            UiParts.OpenUrl(url);
        }
    }
}
