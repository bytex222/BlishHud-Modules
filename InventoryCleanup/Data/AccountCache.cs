using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Blish_HUD;
using Bytex.ModuleShared;
using Newtonsoft.Json;

namespace Bytex.InventoryCleanup.Data
{
    /// <summary>
    /// The last list of the account's items, saved after each full load (<c>cache-account.json</c>), so the window and
    /// its search show something at once when Blish HUD starts, before the API has answered. Only where each item is:
    /// no advice, which is worked out again by the next load.
    /// </summary>
    internal sealed class AccountCache
    {
        private static readonly Logger Logger = Logger.GetLogger<AccountCache>();
        private const int Version = 1;

        private readonly string _path;
        private readonly FileWriter _writer;

        public AccountCache(string directory)
        {
            _path = Path.Combine(directory, "cache-account.json");
            _writer = new FileWriter(_path);
        }

        public void Save(AccountSnapshot snapshot)
        {
            var file = new CacheDto
            {
                Version = Version,
                Account = snapshot.AccountName,
                SavedUtc = snapshot.LoadedUtc,
                HasTradingPost = snapshot.HasTradingPost,
                DeliveryCoins = snapshot.DeliveryCoins,
                Places = snapshot.Places.Select(ToDto).ToList(),
                Extra = snapshot.Extra.Select(ToDto).ToList(),
            };
            _writer.Write(JsonConvert.SerializeObject(file, new JsonSerializerSettings
            {
                NullValueHandling = NullValueHandling.Ignore,
                DefaultValueHandling = DefaultValueHandling.Ignore,
            }));
        }

        /// <summary>The saved list, or null if there's none or it can't be read.</summary>
        public AccountSnapshot Load()
        {
            try
            {
                if (!File.Exists(_path)) return null;
                var file = JsonConvert.DeserializeObject<CacheDto>(File.ReadAllText(_path));
                if (file == null || file.Version != Version || file.Places == null) return null;
                var snapshot = new AccountSnapshot
                {
                    AccountName = file.Account,
                    LoadedUtc = file.SavedUtc,
                    HasTradingPost = file.HasTradingPost,
                    DeliveryCoins = file.DeliveryCoins,
                };
                snapshot.Places.AddRange(file.Places.Select(FromDto));
                snapshot.Extra.AddRange((file.Extra ?? new List<PlaceDto>()).Select(FromDto));
                return snapshot;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Couldn't read the saved list of your items.");
                return null;
            }
        }

        public void Delete()
        {
            try
            {
                _writer.Flush();
                if (File.Exists(_path)) File.Delete(_path);
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Couldn't delete the saved list of your items.");
            }
        }

        public void Flush() => _writer.Flush();

        private static PlaceDto ToDto(Place place) => new PlaceDto
        {
            Kind = place.Kind,
            Name = place.Name,
            Profession = place.Profession,
            Sections = place.Sections.Select(section => new SectionDto
            {
                Title = section.Title,
                Icon = section.IconItemId,
                Slots = section.Slots.Select(slot => slot.IsEmpty && slot.Count == 0 ? null : new SlotDto
                {
                    Id = slot.ItemId,
                    Count = slot.Count,
                    Charges = slot.Charges,
                    Skin = slot.Skin,
                    Upgrades = slot.Upgrades,
                    Infusions = slot.Infusions,
                    Binding = slot.Binding,
                    BoundTo = slot.BoundTo,
                    Tabs = slot.Tabs,
                    Price = slot.Price,
                }).ToList(),
            }).ToList(),
            Equipment = place.Equipment == null ? null : ToDto(place.Equipment),
        };

        private static Place FromDto(PlaceDto dto)
        {
            var place = new Place { Kind = dto.Kind, Name = dto.Name, Profession = dto.Profession };
            foreach (var sectionDto in dto.Sections ?? new List<SectionDto>())
            {
                var section = new Section { Place = place, Title = sectionDto.Title, IconItemId = sectionDto.Icon };
                foreach (var slotDto in sectionDto.Slots ?? new List<SlotDto>())
                {
                    var slot = new Slot { Place = place, Section = section, Index = section.Slots.Count };
                    if (slotDto != null)
                    {
                        slot.ItemId = slotDto.Id;
                        slot.Count = slotDto.Count;
                        slot.Charges = slotDto.Charges;
                        slot.Skin = slotDto.Skin;
                        slot.Upgrades = slotDto.Upgrades;
                        slot.Infusions = slotDto.Infusions;
                        slot.Binding = slotDto.Binding;
                        slot.BoundTo = slotDto.BoundTo;
                        slot.Tabs = slotDto.Tabs;
                        slot.Price = slotDto.Price;
                    }
                    section.Slots.Add(slot);
                }
                place.Sections.Add(section);
            }
            if (dto.Equipment != null) place.Equipment = FromDto(dto.Equipment);
            return place;
        }

        private sealed class CacheDto
        {
            [JsonProperty("version")] public int Version { get; set; }
            [JsonProperty("account")] public string Account { get; set; }
            [JsonProperty("saved")] public DateTime SavedUtc { get; set; }
            [JsonProperty("tradingPost")] public bool HasTradingPost { get; set; }
            [JsonProperty("deliveryCoins")] public int DeliveryCoins { get; set; }
            [JsonProperty("places")] public List<PlaceDto> Places { get; set; }
            [JsonProperty("extra")] public List<PlaceDto> Extra { get; set; }
        }

        private sealed class PlaceDto
        {
            [JsonProperty("kind")] public PlaceKind Kind { get; set; }
            [JsonProperty("name")] public string Name { get; set; }
            [JsonProperty("profession")] public string Profession { get; set; }
            [JsonProperty("sections")] public List<SectionDto> Sections { get; set; }
            [JsonProperty("equipment")] public PlaceDto Equipment { get; set; }
        }

        private sealed class SectionDto
        {
            [JsonProperty("title")] public string Title { get; set; }
            [JsonProperty("icon")] public int Icon { get; set; }
            /// <summary>Null entries are empty slots.</summary>
            [JsonProperty("slots")] public List<SlotDto> Slots { get; set; }
        }

        private sealed class SlotDto
        {
            [JsonProperty("i")] public int Id { get; set; }
            [JsonProperty("c")] public int Count { get; set; }
            [JsonProperty("ch")] public int? Charges { get; set; }
            [JsonProperty("sk")] public int? Skin { get; set; }
            [JsonProperty("u")] public List<int> Upgrades { get; set; }
            [JsonProperty("inf")] public List<int> Infusions { get; set; }
            [JsonProperty("b")] public string Binding { get; set; }
            [JsonProperty("bt")] public string BoundTo { get; set; }
            [JsonProperty("t")] public List<int> Tabs { get; set; }
            [JsonProperty("p")] public int? Price { get; set; }
        }
    }
}
