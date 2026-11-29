using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Threading.Tasks;
using Blish_HUD;
using Gw2Sharp;
using Gw2Sharp.ChatLinks;
using Gw2Sharp.WebApi;
using Gw2Sharp.WebApi.Exceptions;
using Gw2Sharp.WebApi.V2;
using Microsoft.Xna.Framework;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// The language names are looked up in when chat gives a chat code rather than the name. Blish HUD Language follows
    /// Blish HUD's language setting; the game doesn't tell Blish HUD its own.
    /// </summary>
    public enum BackupLanguage
    {
        [Description("Blish HUD Language")] BlishHudLanguage,
        [Description("English")] English,
        [Description("German")] German,
        [Description("French")] French,
        [Description("Spanish")] Spanish,
        [Description("Chinese")] Chinese,
    }

    internal enum LinkKind { Item, Skin, Skill, Trait, Recipe, Outfit, Other }

    /// <summary>What a chat link points to, with its name from the API (null if it couldn't be looked up).</summary>
    internal sealed class LinkedThing
    {
        public string ChatCode { get; set; }
        public LinkKind Kind { get; set; }
        public int Id { get; set; }
        /// <summary>Items only: how many the link is for (1 for a single item).</summary>
        public int Quantity { get; set; } = 1;
        public string Name { get; set; }
        public string IconUrl { get; set; }
        /// <summary>Items only: Junk, Basic, Fine, Masterwork, Rare, Exotic, Ascended or Legendary.</summary>
        public string Rarity { get; set; }

        /// <summary>The game's colour for the item's rarity, as in its tooltips; the hint's gold for anything else.</summary>
        public Color NameColor => Rarity switch
        {
            "Junk" => new Color(0xAA, 0xAA, 0xAA),
            "Basic" => Color.White,
            "Fine" => new Color(0x62, 0xA4, 0xDA),
            "Masterwork" => new Color(0x1A, 0x93, 0x06),
            "Rare" => new Color(0xFC, 0xD0, 0x0B),
            "Exotic" => new Color(0xFF, 0xA4, 0x05),
            "Ascended" => new Color(0xFB, 0x3E, 0x8D),
            "Legendary" => new Color(0xA0, 0x2E, 0xF7),
            _ => ContentService.Colors.Chardonnay,
        };
    }

    /// <summary>
    /// Looks up what a chat link (as GW2 copies it out of chat, "[&amp;AgH1WQAA]") points to, through the GW2 API
    /// (Gw2Sharp, which Blish HUD ships). One request per link, kept for the session, so it stays far inside the API's
    /// rate limit. In Blish HUD's own language it goes through Blish HUD's connection, which shares its cache and rate
    /// limit with every module; that connection is fixed to Blish HUD's language, so any other gets one of its own.
    /// </summary>
    internal sealed class LinkLookup : IDisposable
    {
        private static readonly Logger Log = Logger.GetLogger(typeof(LinkLookup));

        private readonly string _userAgent;
        private readonly ConcurrentDictionary<string, LinkedThing> _cache = new ConcurrentDictionary<string, LinkedThing>();
        // Clients for languages other than Blish HUD's, each made the first time it's needed.
        private readonly ConcurrentDictionary<Locale, Gw2Client> _clients = new ConcurrentDictionary<Locale, Gw2Client>();

        /// <param name="product">The module's name without spaces and its version ("CopyItemName/1.0.0"), for the
        /// User-Agent of the connections it makes itself.</param>
        public LinkLookup(string product)
        {
            _userAgent = $"{product} (Blish HUD module; +https://github.com/mfdavies7/BlishHud-Modules)";
        }

        /// <summary>The API's language; Blish HUD Language follows Blish HUD's language setting.</summary>
        public static Locale LocaleOf(BackupLanguage language)
        {
            if (language == BackupLanguage.BlishHudLanguage)
            {
                // Korean has no names in the API; English as before.
                var blish = GameService.Overlay.UserLocale.Value;
                return blish == Locale.German || blish == Locale.French || blish == Locale.Spanish || blish == Locale.Chinese
                    ? blish : Locale.English;
            }
            return language switch
            {
                BackupLanguage.German => Locale.German,
                BackupLanguage.French => Locale.French,
                BackupLanguage.Spanish => Locale.Spanish,
                BackupLanguage.Chinese => Locale.Chinese,
                _ => Locale.English,
            };
        }

        /// <summary>The language's code ("de"), as the API and the wikis name it.</summary>
        public static string LanguageCode(BackupLanguage language) => LocaleOf(language) switch
        {
            Locale.German => "de",
            Locale.French => "fr",
            Locale.Spanish => "es",
            Locale.Chinese => "zh",
            _ => "en",
        };

        private IGw2WebApiV2Client ClientFor(Locale locale)
        {
            if (locale == GameService.Overlay.UserLocale.Value) return GameService.Gw2WebApi.AnonymousConnection.Client.V2;
            var client = _clients.GetOrAdd(locale, l =>
                new Gw2Client(new Connection(string.Empty, l, userAgent: _userAgent)));
            return client.WebApi.V2;
        }

        /// <summary>What the chat code is, without looking anything up. Null if it isn't a chat code.</summary>
        public static LinkedThing Parse(string chatCode)
        {
            if (chatCode == null || !Gw2ChatLink.TryParse(chatCode, out IGw2ChatLink link)) return null;
            var thing = new LinkedThing { ChatCode = chatCode, Kind = LinkKind.Other };
            switch (link)
            {
                case ItemChatLink item:
                    thing.Kind = LinkKind.Item;
                    thing.Id = item.ItemId;
                    thing.Quantity = Math.Max(1, (int)item.Quantity);
                    break;
                case SkinChatLink skin: thing.Kind = LinkKind.Skin; thing.Id = skin.SkinId; break;
                case SkillChatLink skill: thing.Kind = LinkKind.Skill; thing.Id = skill.SkillId; break;
                case TraitChatLink trait: thing.Kind = LinkKind.Trait; thing.Id = trait.TraitId; break;
                case RecipeChatLink recipe: thing.Kind = LinkKind.Recipe; thing.Id = recipe.RecipeId; break;
                case OutfitChatLink outfit: thing.Kind = LinkKind.Outfit; thing.Id = outfit.OutfitId; break;
            }
            return thing;
        }

        /// <summary>
        /// The chat code with its name filled in, in the language. Recipes are named after the item they make. Throws
        /// <see cref="AbortException"/> if the name couldn't be looked up.
        /// </summary>
        public async Task<LinkedThing> LookUpAsync(LinkedThing thing, BackupLanguage language)
        {
            if (thing.Kind == LinkKind.Other) return thing;
            var locale = LocaleOf(language);
            string key = $"{thing.Kind}:{thing.Id}:{locale}";
            if (_cache.TryGetValue(key, out var known)) return WithQuantity(known, thing);

            var found = new LinkedThing { ChatCode = thing.ChatCode, Kind = thing.Kind, Id = thing.Id };
            try
            {
                var api = ClientFor(locale);
                var token = ModuleLifetime.Token;
                switch (thing.Kind)
                {
                    case LinkKind.Item:
                    case LinkKind.Recipe:
                        // A recipe is named after the item it makes.
                        int itemId = thing.Kind == LinkKind.Recipe ? (await api.Recipes.GetAsync(thing.Id, token)).OutputItemId : thing.Id;
                        var item = await api.Items.GetAsync(itemId, token);
                        (found.Name, found.IconUrl, found.Rarity) = (item.Name, item.Icon.Url?.ToString(), item.Rarity?.RawValue);
                        break;
                    case LinkKind.Skin:
                        var skin = await api.Skins.GetAsync(thing.Id, token);
                        (found.Name, found.IconUrl, found.Rarity) = (skin.Name, skin.Icon.Url?.ToString(), skin.Rarity?.RawValue);
                        break;
                    case LinkKind.Skill:
                        var skill = await api.Skills.GetAsync(thing.Id, token);
                        (found.Name, found.IconUrl) = (skill.Name, skill.Icon?.Url?.ToString());
                        break;
                    case LinkKind.Trait:
                        var trait = await api.Traits.GetAsync(thing.Id, token);
                        (found.Name, found.IconUrl) = (trait.Name, trait.Icon.Url?.ToString());
                        break;
                    case LinkKind.Outfit:
                        var outfit = await api.Outfits.GetAsync(thing.Id, token);
                        (found.Name, found.IconUrl) = (outfit.Name, outfit.Icon.Url?.ToString());
                        break;
                }
            }
            catch (NotFoundException)
            {
                throw new AbortException("The API doesn't know that one.");
            }
            catch (OperationCanceledException) when (ModuleLifetime.Ended)
            {
                ModuleLifetime.ThrowIfEnded(); // turned off mid-request: nothing to log or show
            }
            catch (Exception ex) when (!(ex is AbortException))
            {
                Log.Warn(ex, $"Couldn't look up {thing.Kind} {thing.Id}.");
                Blocked.Check(ex);
                throw new AbortException("Couldn't look up its name. Try again.");
            }

            if (string.IsNullOrWhiteSpace(found.Name)) throw new AbortException("It has no name in the API.");
            _cache[key] = found;
            return WithQuantity(found, thing);
        }

        private static LinkedThing WithQuantity(LinkedThing named, LinkedThing linked) => new LinkedThing
        {
            ChatCode = linked.ChatCode,
            Kind = named.Kind,
            Id = named.Id,
            Quantity = linked.Quantity,
            Name = named.Name,
            IconUrl = named.IconUrl,
            Rarity = named.Rarity,
        };

        public void Dispose()
        {
            foreach (var client in _clients.Values) client.Dispose();
            _clients.Clear();
        }
    }
}
