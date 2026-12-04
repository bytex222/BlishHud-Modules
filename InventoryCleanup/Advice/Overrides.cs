using System;
using System.Collections.Generic;
using System.IO;
using Blish_HUD;
using Bytex.ModuleShared;
using Newtonsoft.Json;

namespace Bytex.InventoryCleanup.Advice
{
    /// <summary>
    /// The advice the player chose for items (Always Keep, or Set Advice), by item id, which wins over the module's own.
    /// Saved in overrides.json in the module's folder.
    /// </summary>
    internal sealed class Overrides
    {
        private static readonly Logger Logger = Logger.GetLogger<Overrides>();

        private readonly FileWriter _writer;
        private readonly Dictionary<int, AdviceKind> _chosen = new Dictionary<int, AdviceKind>();
        // Names, so the Kept Items list can show items the account no longer has.
        private readonly Dictionary<int, string> _names = new Dictionary<int, string>();

        /// <summary>Raised on the thread that made the change, once the save is queued (the file is written in the background).</summary>
        public event Action Changed;

        public Overrides(string directory)
        {
            string path = Path.Combine(directory, "overrides.json");
            _writer = new FileWriter(path);
            try
            {
                if (!File.Exists(path)) return;
                var file = JsonConvert.DeserializeObject<SavedFile>(File.ReadAllText(path));
                foreach (var entry in file?.Items ?? new List<SavedItem>())
                {
                    // Open or Use was split into Open and Use: a choice of it is kept as Use.
                    string name = entry.Advice == "OpenOrUse" ? nameof(AdviceKind.Use) : entry.Advice;
                    if (!Enum.TryParse(name, out AdviceKind advice)) continue;
                    _chosen[entry.Id] = advice;
                    _names[entry.Id] = entry.Name;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Couldn't read overrides.json; starting with no chosen advice.");
            }
        }

        public bool TryGet(int itemId, out AdviceKind advice)
        {
            lock (_chosen) return _chosen.TryGetValue(itemId, out advice);
        }

        /// <summary>The chosen advice for every item, with the item's name when it was chosen.</summary>
        public List<(int id, string name, AdviceKind advice)> All()
        {
            var list = new List<(int, string, AdviceKind)>();
            lock (_chosen)
                foreach (var entry in _chosen) list.Add((entry.Key, _names.TryGetValue(entry.Key, out var n) ? n : $"Item {entry.Key}", entry.Value));
            list.Sort((a, b) => string.Compare(a.Item2, b.Item2, StringComparison.CurrentCultureIgnoreCase));
            return list;
        }

        public void Set(int itemId, string name, AdviceKind advice)
        {
            lock (_chosen)
            {
                _chosen[itemId] = advice;
                _names[itemId] = name;
            }
            Save();
        }

        public void Remove(int itemId)
        {
            lock (_chosen)
            {
                _chosen.Remove(itemId);
                _names.Remove(itemId);
            }
            Save();
        }

        public void Flush() => _writer.Flush();

        private void Save()
        {
            var file = new SavedFile { Version = 1 };
            lock (_chosen)
                foreach (var entry in _chosen)
                    file.Items.Add(new SavedItem { Id = entry.Key, Name = _names.TryGetValue(entry.Key, out var n) ? n : null, Advice = entry.Value.ToString() });
            _writer.Write(JsonConvert.SerializeObject(file, Formatting.Indented));
            Changed?.Invoke();
        }

        private sealed class SavedFile
        {
            [JsonProperty("version")] public int Version { get; set; }
            [JsonProperty("items")] public List<SavedItem> Items { get; set; } = new List<SavedItem>();
        }

        private sealed class SavedItem
        {
            [JsonProperty("id")] public int Id { get; set; }
            [JsonProperty("name")] public string Name { get; set; }
            [JsonProperty("advice")] public string Advice { get; set; }
        }
    }
}
