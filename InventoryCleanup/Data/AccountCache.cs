using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Blish_HUD;
using Bytex.InventoryCleanup.Advice;
using Bytex.ModuleShared;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Bytex.InventoryCleanup.Data
{
    /// <summary>
    /// The last list of the account's items, saved after each load (<c>cache-account.json</c>), so the window, its search
    /// and Display in Inventory work at once when Blish HUD starts, before the API has answered: where each item is,
    /// and the advice it had, which the next load works out again.
    /// </summary>
    internal sealed class AccountCache
    {
        private static readonly Logger Logger = Logger.GetLogger<AccountCache>();
        // 3: advice and place kinds saved by name, so adding a kind doesn't shift the others.
        // 5: unlocks, collection progress and luck too, so the advice can be worked out again without the API key.
        private const int Version = 5;

        private readonly string _path;
        private readonly FileWriter _writer;

        public AccountCache(string directory)
        {
            _path = Path.Combine(directory, "cache-account.json");
            _writer = new FileWriter(_path);
        }

        /// <summary>Saves the list with its advice, in the background.</summary>
        /// <param name="verdicts">Each slot's verdict, as <see cref="Advisor.Advise"/> made them (not yet in the slots).</param>
        public void Save(AccountSnapshot snapshot, IReadOnlyDictionary<Slot, Verdict> verdicts)
        {
            VerdictDto VerdictOf(Slot slot) => ToDto(verdicts.TryGetValue(slot, out var verdict) ? verdict : null);
            var file = new CacheDto
            {
                Version = Version,
                Account = snapshot.AccountName,
                SavedUtc = snapshot.LoadedUtc,
                HasTradingPost = snapshot.HasTradingPost,
                DeliveryCoins = snapshot.DeliveryCoins,
                Unlocks = snapshot.HasUnlocks ? snapshot.Unlocks : null,
                Achievements = snapshot.HasProgression
                    ? snapshot.Achievements.ToDictionary(a => a.Key, a => new AchievementDto { Done = a.Value.done, Bits = a.Value.bits.Count == 0 ? null : a.Value.bits.ToList() })
                    : null,
                Luck = snapshot.Luck,
                FailedCharacters = snapshot.FailedCharacters.Count == 0 ? null : snapshot.FailedCharacters,
                Places = snapshot.Places.Select(p => ToDto(p, VerdictOf)).ToList(),
                Extra = snapshot.Extra.Select(p => ToDto(p, VerdictOf)).ToList(),
            };
            _writer.Write(JsonConvert.SerializeObject(file, Json.Compact));

        }

        /// <summary>The saved list, or null if there's none or it can't be read.</summary>
        public AccountSnapshot Load()
        {
            try
            {
                if (!File.Exists(_path)) return null;
                string text = File.ReadAllText(_path);
                // An older file is dropped before it's read: its advice names may no longer exist.
                if (JsonConvert.DeserializeObject<VersionDto>(text)?.Version != Version) return null;
                var file = JsonConvert.DeserializeObject<CacheDto>(text);
                if (file == null || file.Places == null) return null;
                var snapshot = new AccountSnapshot
                {
                    AccountName = file.Account,
                    LoadedUtc = file.SavedUtc,
                    HasTradingPost = file.HasTradingPost,
                    DeliveryCoins = file.DeliveryCoins,
                    HasUnlocks = file.Unlocks != null,
                    Unlocks = file.Unlocks ?? new AccountUnlocks(),
                    HasProgression = file.Achievements != null,
                    Achievements = (file.Achievements ?? new Dictionary<int, AchievementDto>())
                        .ToDictionary(a => a.Key, a => (a.Value.Done, new HashSet<int>(a.Value.Bits ?? new List<int>()))),
                    Luck = file.Luck,
                    FailedCharacters = file.FailedCharacters ?? new List<string>(),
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

        private static PlaceDto ToDto(Place place, Func<Slot, VerdictDto> verdictOf) => new PlaceDto
        {
            Kind = place.Kind,
            Name = place.Name,
            Profession = place.Profession,
            EmptyBagSlots = place.EmptyBagSlots,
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
                    EquipSlot = slot.EquipSlot,
                    EquippedNow = slot.EquippedNow,
                    FromArmory = slot.FromArmory,
                    Price = slot.Price,
                    Verdict = verdictOf(slot),
                }).ToList(),
            }).ToList(),
            Equipment = place.Equipment == null ? null : ToDto(place.Equipment, verdictOf),
        };

        private static Place FromDto(PlaceDto dto)
        {
            var place = new Place { Kind = dto.Kind, Name = dto.Name, Profession = dto.Profession, EmptyBagSlots = dto.EmptyBagSlots };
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
                        slot.EquipSlot = slotDto.EquipSlot;
                        slot.EquippedNow = slotDto.EquippedNow;
                        slot.FromArmory = slotDto.FromArmory;
                        slot.Price = slotDto.Price;
                        slot.Verdict = FromDto(slotDto.Verdict);
                    }
                    section.Slots.Add(slot);
                }
                place.Sections.Add(section);
            }
            if (dto.Equipment != null) place.Equipment = FromDto(dto.Equipment);
            return place;
        }

        private static VerdictDto ToDto(Verdict verdict) => verdict == null ? null : new VerdictDto
        {
            Advice = verdict.Advice,
            Reason = verdict.Reason,
            Notes = verdict.Notes.Count == 0 ? null : verdict.Notes,
            Chosen = verdict.Chosen,
            Vendor = verdict.Vendor,
            TradingPost = verdict.TradingPost,
            TradingPostSell = verdict.TradingPostSell,
            TradingPostBuy = verdict.TradingPostBuy,
            Salvage = verdict.SalvageEstimate,
            Also = verdict.Also.Count == 0 ? null : verdict.Also.Select(a => new AlsoDto { Advice = a.Advice, Reason = a.Reason }).ToList(),
            Collections = verdict.Collections,
            SalvageParts = verdict.SalvageParts?.Select(p => new SalvagePartDto { Id = p.ItemId, Name = p.Name, Amount = p.Amount, Each = p.Each }).ToList(),
        };

        private static Verdict FromDto(VerdictDto dto) => dto == null ? null : new Verdict(dto.Advice, dto.Reason)
        {
            Notes = dto.Notes ?? new List<string>(),
            Chosen = dto.Chosen,
            Vendor = dto.Vendor,
            TradingPost = dto.TradingPost,
            TradingPostSell = dto.TradingPostSell,
            TradingPostBuy = dto.TradingPostBuy,
            SalvageEstimate = dto.Salvage,
            Also = dto.Also?.Select(a => new Verdict(a.Advice, a.Reason)).ToList() ?? new List<Verdict>(),
            Collections = dto.Collections,
            SalvageParts = dto.SalvageParts?.Select(p => new SalvagePart { ItemId = p.Id, Name = p.Name, Amount = p.Amount, Each = p.Each }).ToList(),
        };

        private sealed class CacheDto
        {
            [JsonProperty("version")] public int Version { get; set; }
            [JsonProperty("account")] public string Account { get; set; }
            [JsonProperty("saved")] public DateTime SavedUtc { get; set; }
            [JsonProperty("tradingPost")] public bool HasTradingPost { get; set; }
            [JsonProperty("deliveryCoins")] public int DeliveryCoins { get; set; }
            /// <summary>Null without the unlocks permission.</summary>
            [JsonProperty("unlocks")] public AccountUnlocks Unlocks { get; set; }
            /// <summary>Null without the progression permission.</summary>
            [JsonProperty("achievements")] public Dictionary<int, AchievementDto> Achievements { get; set; }
            // Kept when 0, which isn't the same as unknown.
            [JsonProperty("luck")] public long? Luck { get; set; }
            [JsonProperty("failed")] public List<string> FailedCharacters { get; set; }
            [JsonProperty("places")] public List<PlaceDto> Places { get; set; }
            [JsonProperty("extra")] public List<PlaceDto> Extra { get; set; }
        }

        private sealed class AchievementDto
        {
            [JsonProperty("d")] public bool Done { get; set; }
            [JsonProperty("b")] public List<int> Bits { get; set; }
        }

        private sealed class PlaceDto
        {
            [JsonProperty("kind"), JsonConverter(typeof(StringEnumConverter))] public PlaceKind Kind { get; set; }
            [JsonProperty("name")] public string Name { get; set; }
            [JsonProperty("profession")] public string Profession { get; set; }
            [JsonProperty("emptyBags")] public int EmptyBagSlots { get; set; }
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
            [JsonProperty("es")] public string EquipSlot { get; set; }
            [JsonProperty("en")] public bool EquippedNow { get; set; }
            [JsonProperty("fa")] public bool FromArmory { get; set; }
            [JsonProperty("p")] public int? Price { get; set; }
            [JsonProperty("v")] public VerdictDto Verdict { get; set; }
        }

        private sealed class VerdictDto
        {
            // Kept even when it's the enum's first value: the cache leaves default values out.
            [JsonProperty("a", DefaultValueHandling = DefaultValueHandling.Include), JsonConverter(typeof(StringEnumConverter))] public AdviceKind Advice { get; set; }
            [JsonProperty("r")] public string Reason { get; set; }
            [JsonProperty("n")] public List<string> Notes { get; set; }
            [JsonProperty("ch")] public bool Chosen { get; set; }
            [JsonProperty("vn")] public int? Vendor { get; set; }
            [JsonProperty("tp")] public int? TradingPost { get; set; }
            [JsonProperty("sv")] public int? Salvage { get; set; }
            [JsonProperty("sp")] public List<SalvagePartDto> SalvageParts { get; set; }
            [JsonProperty("tps")] public int? TradingPostSell { get; set; }
            [JsonProperty("tpb")] public int? TradingPostBuy { get; set; }
            [JsonProperty("also")] public List<AlsoDto> Also { get; set; }
            [JsonProperty("col")] public List<string> Collections { get; set; }
        }

        private sealed class VersionDto
        {
            [JsonProperty("version")] public int Version { get; set; }
        }

        private sealed class AlsoDto
        {
            [JsonProperty("a", DefaultValueHandling = DefaultValueHandling.Include), JsonConverter(typeof(StringEnumConverter))] public AdviceKind Advice { get; set; }
            [JsonProperty("r")] public string Reason { get; set; }
        }

        private sealed class SalvagePartDto
        {
            [JsonProperty("i")] public int Id { get; set; }
            [JsonProperty("n")] public string Name { get; set; }
            [JsonProperty("a")] public double Amount { get; set; }
            [JsonProperty("e")] public int? Each { get; set; }
        }
    }
}
