using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Blish_HUD;
using Bytex.ModuleShared;
using Gw2Sharp.ChatLinks;
using Newtonsoft.Json;

namespace Bytex.TyriaSearch
{
    /// <summary>
    /// The websites a result's menu can open, from <c>external-links.json</c> (written with the defaults the first time,
    /// for the player to edit), as Inventory Cleanup's: each a name, an address in which @@name@@, @@chat@@ and @@id@@
    /// are the result's name, chat code and game id, and optionally the kinds of result it's for. A link is offered only
    /// for results that have everything its address uses.
    /// </summary>
    internal sealed class ExternalLinks
    {
        private static readonly Logger Logger = Logger.GetLogger<ExternalLinks>();

        internal sealed class Link
        {
            [JsonProperty("name")] public string Name { get; set; }
            [JsonProperty("url")] public string Url { get; set; }
            /// <summary>
            /// The kinds of result it's for (Item, Skill, Trait, Waypoint, PointOfInterest, Vista, Npc, Event, Effect,
            /// Portal, RenownHeart, HeroChallenge, MasteryPoint, Adventure, WikiPage); empty or missing for every kind.
            /// </summary>
            [JsonProperty("kinds", NullValueHandling = NullValueHandling.Ignore)] public List<string> Kinds { get; set; }

            internal bool IsFor(EntryKind kind) =>
                Kinds == null || Kinds.Count == 0 || Kinds.Any(k => string.Equals(k?.Trim(), kind.ToString(), StringComparison.OrdinalIgnoreCase));
        }

        private static readonly List<string> ItemsOnly = new List<string> { nameof(EntryKind.Item) };

        private static readonly List<Link> Defaults = new List<Link>
        {
            // gw2efficiency has no page for an item; its calculator is the only one that takes an item's id.
            new Link { Name = "Open in gw2efficiency's Crafting Calculator", Url = "https://gw2efficiency.com/crafting/calculator/a~0!b~1!c~0!d~1-@@id@@", Kinds = ItemsOnly },
            new Link { Name = "Open on GW2BLTC", Url = "https://www.gw2bltc.com/en/item/@@id@@", Kinds = ItemsOnly },
            new Link { Name = "Open on GW2TP", Url = "https://www.gw2tp.com/item/@@id@@", Kinds = ItemsOnly },
        };

        private readonly string _path;
        private List<Link> _links;
        private DateTime _readTime;

        public ExternalLinks(string directory) => _path = Path.Combine(directory, "external-links.json");

        /// <summary>The links, read again whenever the file has changed.</summary>
        public IReadOnlyList<Link> All
        {
            get
            {
                try
                {
                    if (!File.Exists(_path))
                    {
                        File.WriteAllText(_path, JsonConvert.SerializeObject(Defaults, Formatting.Indented));
                        _links = Defaults;
                        _readTime = File.GetLastWriteTimeUtc(_path);
                    }
                    var written = File.GetLastWriteTimeUtc(_path);
                    if (_links == null || written != _readTime)
                    {
                        _links = (JsonConvert.DeserializeObject<List<Link>>(File.ReadAllText(_path)) ?? new List<Link>())
                            .Where(l => !string.IsNullOrWhiteSpace(l?.Name) && !string.IsNullOrWhiteSpace(l.Url)).ToList();
                        _readTime = written;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn(ex, $"Couldn't read {Path.GetFileName(_path)}; using the default links.");
                    Blocked.Check(ex, _path);
                    _links = _links ?? Defaults;
                }
                return _links;
            }
        }

        /// <summary>The links that can be filled in for the entry, in the file's order.</summary>
        public IEnumerable<Link> For(SearchEntry entry) => All.Where(l => l.IsFor(entry.Kind) && AddressFor(l, entry) != null);

        /// <summary>The link's address for the entry, or null if the entry lacks something it uses.</summary>
        private static string AddressFor(Link link, SearchEntry entry)
        {
            string url = link.Url;
            if (url.Contains("@@name@@"))
            {
                if (string.IsNullOrEmpty(entry.Name)) return null;
                url = url.Replace("@@name@@", Uri.EscapeDataString(entry.Name));
            }
            if (url.Contains("@@chat@@"))
            {
                // A nearest waypoint's code isn't the result's own.
                if (entry.ChatLink == null || entry.LinkIsNearestWaypoint) return null;
                url = url.Replace("@@chat@@", Uri.EscapeDataString(entry.ChatLink));
            }
            if (url.Contains("@@id@@"))
            {
                int? id = GameId(entry);
                if (id == null) return null;
                url = url.Replace("@@id@@", id.Value.ToString());
            }
            return url;
        }

        /// <summary>The game id in the entry's own chat code: an item's, skill's, trait's or landmark's.</summary>
        private static int? GameId(SearchEntry entry)
        {
            if (entry.ChatLink == null || entry.LinkIsNearestWaypoint || !Gw2ChatLink.TryParse(entry.ChatLink, out IGw2ChatLink link)) return null;
            return link switch
            {
                ItemChatLink item => item.ItemId,
                SkillChatLink skill => skill.SkillId,
                TraitChatLink trait => trait.TraitId,
                PointOfInterestChatLink poi => poi.PointOfInterestId,
                _ => (int?)null,
            };
        }

        /// <summary>Opens the link for the entry in the browser; returns what went wrong, or null.</summary>
        public static string Open(Link link, SearchEntry entry)
        {
            string url = AddressFor(link, entry);
            // Only web addresses: Process.Start would run anything else the file names.
            if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            {
                Logger.Warn($"Not opening {url ?? link.Url}: external-links.json may only list http and https addresses.");
                return "That link isn't a web address.";
            }
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return null;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't open {url}");
                return "Couldn't open your browser.";
            }
        }
    }
}
