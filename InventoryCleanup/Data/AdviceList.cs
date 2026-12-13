using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Blish_HUD;
using Bytex.InventoryCleanup.Advice;
using Bytex.ModuleShared;
using Newtonsoft.Json;

namespace Bytex.InventoryCleanup.Data
{
    /// <summary>advice-list.json: advice the module knows that no API gives (gobblers, first).</summary>
    internal sealed class AdviceListFile
    {
        /// <summary>The list's version: a module update with a higher one replaces the built-in entries.</summary>
        [JsonProperty("version")] public int Version { get; set; }
        /// <summary>What the file is, for the player who opens it.</summary>
        [JsonProperty("about")] public string About { get; set; }
        /// <summary>What an entry holds, for the player who opens it.</summary>
        [JsonProperty("format")] public string Format { get; set; }
        [JsonProperty("entries")] public List<AdviceListEntry> Entries { get; set; } = new List<AdviceListEntry>();
    }

    /// <summary>One item's advice.</summary>
    internal sealed class AdviceListEntry
    {
        /// <summary>The item's name (English in the built-in list); matched when there's no <see cref="Id"/>.</summary>
        [JsonProperty("item")] public string Item { get; set; }
        [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)] public int? Id { get; set; }
        /// <summary>An <see cref="AdviceKind"/> name.</summary>
        [JsonProperty("advice")] public string Advice { get; set; }
        /// <summary>The sentence shown; needed for anything but Gobbler.</summary>
        [JsonProperty("reason", NullValueHandling = NullValueHandling.Ignore)] public string Reason { get; set; }
        /// <summary>For Gobbler: the gizmo that takes the item.</summary>
        [JsonProperty("gobbler", NullValueHandling = NullValueHandling.Ignore)] public GobblerTrade Gobbler { get; set; }
        /// <summary>From the module's own list: replaced when an update brings a newer one.</summary>
        [JsonProperty("builtIn", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool BuiltIn { get; set; }

        [JsonIgnore] public AdviceKind Kind { get; set; }
    }

    /// <summary>One trade a gobbler (a portable converter) makes.</summary>
    internal sealed class GobblerTrade
    {
        [JsonProperty("name")] public string Name { get; set; }
        /// <summary>The gizmo's game id.</summary>
        [JsonProperty("id")] public int Id { get; set; }
        /// <summary>How many of the item one trade takes.</summary>
        [JsonProperty("takes")] public int Takes { get; set; }
        /// <summary>What else each trade takes; null if nothing.</summary>
        [JsonProperty("with", NullValueHandling = NullValueHandling.Ignore)] public List<ItemAmount> With { get; set; }
        /// <summary>Trades a day; null: no limit.</summary>
        [JsonProperty("dailyTrades")] public int? DailyTrades { get; set; }
        /// <summary>What a trade gives ("a Gift from Mawdrey II").</summary>
        [JsonProperty("gives")] public string Gives { get; set; }
    }

    internal sealed class ItemAmount
    {
        [JsonProperty("item")] public string Item { get; set; }
        [JsonProperty("id")] public int Id { get; set; }
        [JsonProperty("count")] public int Count { get; set; }
    }

    /// <summary>The usable entries of the advice list, by item.</summary>
    internal sealed class AdviceList
    {
        public static readonly AdviceList Empty = new AdviceList(new List<AdviceListEntry>());

        private readonly Dictionary<int, List<AdviceListEntry>> _byId = new Dictionary<int, List<AdviceListEntry>>();
        private readonly Dictionary<string, List<AdviceListEntry>> _byName = new Dictionary<string, List<AdviceListEntry>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, List<AdviceListEntry>> _byGobbler = new Dictionary<int, List<AdviceListEntry>>();

        public AdviceList(List<AdviceListEntry> entries)
        {
            foreach (var entry in entries)
            {
                if (entry.Id is int id) Add(_byId, id, entry);
                else Add(_byName, entry.Item, entry);
                if (entry.Kind == AdviceKind.Gobbler) Add(_byGobbler, entry.Gobbler.Id, entry);
            }
        }

        private static void Add<TKey>(Dictionary<TKey, List<AdviceListEntry>> map, TKey key, AdviceListEntry entry)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = new List<AdviceListEntry>();
            list.Add(entry);
        }

        /// <summary>The entries for an item, by its id, or by its name for entries without one; in the file's order.</summary>
        public IEnumerable<AdviceListEntry> For(int id, string name)
        {
            var byId = _byId.TryGetValue(id, out var a) ? a : Enumerable.Empty<AdviceListEntry>();
            var byName = name != null && _byName.TryGetValue(name, out var b) ? b : Enumerable.Empty<AdviceListEntry>();
            return byId.Concat(byName);
        }

        /// <summary>The trades of the gobbler with this game id; empty if it isn't one.</summary>
        public IReadOnlyList<AdviceListEntry> TradesOf(int gobblerId) =>
            _byGobbler.TryGetValue(gobblerId, out var list) ? list : (IReadOnlyList<AdviceListEntry>)Array.Empty<AdviceListEntry>();

        /// <summary>Every gobbler's game id and every item a trade takes, for their details.</summary>
        public IEnumerable<int> ItemIds() =>
            _byGobbler.Keys.Concat(_byGobbler.Values.SelectMany(l => l).SelectMany(e => new[] { e.Id ?? 0 }
                .Concat(e.Gobbler.With?.Select(w => w.Id) ?? Enumerable.Empty<int>()))).Where(id => id > 0).Distinct();
    }

    /// <summary>
    /// Keeps advice-list.json in the module's folder: the module's own list (embedded in the DLL) written out when the
    /// file is missing, the file read as it is when it's there (so players can add or fix entries), and the built-in
    /// entries replaced when the module brings a newer list, keeping the player's. Read again when the file changes.
    /// </summary>
    internal sealed class AdviceListStore
    {
        private static readonly Logger Logger = Logger.GetLogger<AdviceListStore>();
        private const string FileName = "advice-list.json";

        private readonly string _path;
        private readonly object _lock = new object();
        private AdviceList _list;
        private DateTime _readStamp;

        public AdviceListStore(string directory) => _path = Path.Combine(directory, FileName);

        /// <summary>The list, read again if the file changed since. Off the update thread: it may read and write the file.</summary>
        public AdviceList Current()
        {
            lock (_lock)
            {
                if (_list != null && Stamp() == _readStamp) return _list;
                _list = Load();
                _readStamp = Stamp();
                return _list;
            }
        }

        private DateTime Stamp()
        {
            try
            {
                return File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
            }
            catch (Exception)
            {
                return DateTime.MinValue;
            }
        }

        private AdviceList Load()
        {
            var builtIn = BuiltIn();
            if (builtIn == null) return AdviceList.Empty;
            if (!File.Exists(_path))
            {
                Save(builtIn, "Wrote the built-in advice list");
                return Usable(builtIn);
            }

            AdviceListFile file;
            try
            {
                file = JsonConvert.DeserializeObject<AdviceListFile>(File.ReadAllText(_path));
                if (file?.Entries == null) throw new JsonException("It has no entries list.");
            }
            catch (Exception ex)
            {
                // Left as it is, so the player's work isn't lost: fixing or deleting it is theirs to do.
                Logger.Warn(ex, $"Couldn't read {_path}; using the built-in advice list until it's fixed (delete it to get the built-in one back).");
                return Usable(builtIn);
            }

            if (builtIn.Version > file.Version)
            {
                // The player's entries first, so theirs decide where both give an item one advice.
                file.Entries = file.Entries.Where(e => e != null && !e.BuiltIn).Concat(builtIn.Entries).ToList();
                file.Version = builtIn.Version;
                file.About = builtIn.About;
                file.Format = builtIn.Format;
                Save(file, $"Updated the advice list's built-in entries to version {builtIn.Version}");
            }
            return Usable(file);
        }

        /// <summary>The list embedded in the module; null if it can't be read (a broken build).</summary>
        private static AdviceListFile BuiltIn()
        {
            try
            {
                using (var stream = typeof(AdviceListStore).Assembly.GetManifestResourceStream(FileName))
                using (var reader = new StreamReader(stream))
                    return JsonConvert.DeserializeObject<AdviceListFile>(reader.ReadToEnd());
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Couldn't read the built-in advice list.");
                return null;
            }
        }

        private void Save(AdviceListFile file, string what)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                FileWriter.WriteAtomic(_path, JsonConvert.SerializeObject(file, Formatting.Indented) + Environment.NewLine);
                Logger.Info($"{what} to {_path}.");
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't write {_path}.");
                Blocked.Check(ex, _path);
            }
        }

        /// <summary>The entries that can be used; the rest are logged and left out.</summary>
        private AdviceList Usable(AdviceListFile file)
        {
            var usable = new List<AdviceListEntry>();
            foreach (var entry in file.Entries)
            {
                string problem = Problem(entry);
                if (problem == null) usable.Add(entry);
                else Logger.Warn($"Skipping an entry of {FileName} ({entry?.Item ?? entry?.Id?.ToString() ?? "no item"}): {problem}");
            }
            return new AdviceList(usable);
        }

        private static string Problem(AdviceListEntry entry)
        {
            if (entry == null) return "it's empty.";
            if (!(entry.Id > 0) && string.IsNullOrWhiteSpace(entry.Item)) return "it has neither an id nor an item name.";
            if (!Enum.TryParse(entry.Advice, out AdviceKind kind) || kind == AdviceKind.NoAdvice || kind == AdviceKind.Equipped)
                return $"\"{entry.Advice}\" isn't an advice.";
            entry.Kind = kind;
            if (kind == AdviceKind.Gobbler)
            {
                var gobbler = entry.Gobbler;
                if (gobbler == null || gobbler.Id <= 0 || gobbler.Takes <= 0 || string.IsNullOrWhiteSpace(gobbler.Name))
                    return "a Gobbler entry needs gobbler with a name, an id and takes.";
                if (gobbler.With != null && gobbler.With.Any(w => w == null || w.Id <= 0 || w.Count <= 0))
                    return "everything in with needs an id and a count.";
            }
            else if (string.IsNullOrWhiteSpace(entry.Reason)) return "it needs a reason.";
            return null;
        }
    }
}
