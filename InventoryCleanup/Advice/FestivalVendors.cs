using System;
using System.Collections.Generic;
using System.Linq;
using Bytex.InventoryCleanup.Data;

namespace Bytex.InventoryCleanup.Advice
{
    /// <summary>
    /// The festivals whose vendors are there only while they run, known by words in the vendor's name (the wiki marks
    /// items, not vendors, as seasonal), and when each is on: by the wiki's release calendar ("A Very Merry Wintersday
    /// 2026", its start and end), or for April Fools' Day, which the calendar doesn't list, by the date.
    /// </summary>
    internal sealed class FestivalVendors
    {
        private static readonly FestivalVendors[] All =
        {
            new FestivalVendors(new[] { "Lunar New Year" }, new[] { "Lunar New Year" }),
            new FestivalVendors(new[] { "Super Adventure" }, new[] { "Super Adventure" }),
            new FestivalVendors(new[] { "Dragon Bash" }, new[] { "Dragon Bash" }),
            new FestivalVendors(new[] { "Four Winds" }, new[] { "Four Winds", "Zephyrite" }),
            new FestivalVendors(new[] { "Mad King", "Halloween" }, new[] { "Mad King", "Halloween" }),
            new FestivalVendors(new[] { "Wintersday" }, new[] { "Wintersday" }),
            new FestivalVendors(new string[0], new[] { "April Fools", "Dog (choya)" }, AprilFools),
        };

        // "Festival Vendor" and the like, which aren't any one festival's: there only part of the year, but when isn't known.
        private const string AnyFestival = "Festival";

        private readonly string[] _releaseWords;
        private readonly string[] _vendorWords;
        private readonly Func<DateTime, bool> _onByDate;

        private FestivalVendors(string[] releaseWords, string[] vendorWords, Func<DateTime, bool> onByDate = null)
        {
            _releaseWords = releaseWords;
            _vendorWords = vendorWords;
            _onByDate = onByDate;
        }

        /// <summary>The festivals on at this time (UTC), from the release calendar's dates (null: none known).</summary>
        public static List<FestivalVendors> On(DateTime utcNow, IReadOnlyCollection<Festival> calendar)
        {
            var today = utcNow.Date;
            var running = (calendar ?? Array.Empty<Festival>()).Where(f => f.Start.Date <= today && today <= f.End.Date).ToList();
            return All.Where(f => f._onByDate?.Invoke(today) == true
                || running.Any(r => f._releaseWords.Any(w => Has(r.Name, w)))).ToList();
        }

        /// <summary>Whether this festival's vendors include this one.</summary>
        public bool Sells(string vendor) => _vendorWords.Any(w => Has(vendor, w));

        /// <summary>Whether a vendor is there only during a festival.</summary>
        public static bool Any(string vendor) => Has(vendor, AnyFestival) || All.Any(f => f.Sells(vendor));

        // The day before and after too: the game's day isn't the player's.
        private static bool AprilFools(DateTime today) =>
            today >= new DateTime(today.Year, 3, 31) && today <= new DateTime(today.Year, 4, 2);

        private static bool Has(string text, string word) =>
            text != null && text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
