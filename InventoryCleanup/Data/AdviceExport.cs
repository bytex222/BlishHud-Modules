using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Bytex.InventoryCleanup.Advice;

namespace Bytex.InventoryCleanup.Data
{
    /// <summary>
    /// Every advised slot of a result as a CSV spreadsheet, one row a slot, for checking the advice outside the game.
    /// <see cref="Take"/> runs on the update thread (re-advice puts new verdicts on the same slots there);
    /// <see cref="Write"/> anywhere.
    /// </summary>
    internal sealed class AdviceExport
    {
        private static readonly string[] Header =
        {
            "Place", "Section", "Slot", "Item ID", "Name", "Rarity", "Type", "Detail Type", "Level", "Count", "Binding",
            "Advice", "Chosen", "Reason", "Also", "Notes", "Collections",
            "Trading Post after Fees (Copper)", "Sell Listing (Copper)", "Buy Order (Copper)", "Vendor (Copper)",
            "Salvage Estimate (Copper)", "Salvage Parts", "Upgrades", "Infusions", "Chat Link",
        };

        private readonly List<(Slot slot, Verdict verdict)> _rows;
        private readonly CleanupResult _result;

        private AdviceExport(CleanupResult result, List<(Slot, Verdict)> rows)
        {
            _result = result;
            _rows = rows;
        }

        public int Count => _rows.Count;

        /// <summary>The result's slots holding something, each with the verdict it has now, in the window's order.</summary>
        public static AdviceExport Take(CleanupResult result) => new AdviceExport(result,
            result.Account.AllSlots.Where(s => !s.IsEmpty && s.Count > 0).Select(s => (s, s.Verdict)).ToList());

        /// <summary>Writes the spreadsheet, UTF-8 with a byte order mark so Excel reads accented names right. Throws as File does.</summary>
        public void Write(string path)
        {
            var text = new StringBuilder();
            Line(text, Header);
            foreach (var (slot, verdict) in _rows)
            {
                var item = _result.Item(slot.ItemId);
                Line(text, new[]
                {
                    slot.Place.Name,
                    slot.Section?.Title,
                    (slot.Index + 1).ToString(CultureInfo.InvariantCulture),
                    slot.ItemId.ToString(CultureInfo.InvariantCulture),
                    item?.Name,
                    item?.Rarity,
                    item?.Type,
                    item?.Details?.Type,
                    item == null ? null : item.Level.ToString(CultureInfo.InvariantCulture),
                    slot.Count.ToString(CultureInfo.InvariantCulture),
                    Bindings.Text(slot, item),
                    verdict == null ? Advices.Label(Advices.Of(slot)) : Advices.Label(verdict.Advice),
                    verdict?.Chosen == true ? "Yes" : "",
                    verdict?.Reason,
                    verdict == null ? null : string.Join(" | ", verdict.Also.Select(a => $"{Advices.Label(a.Advice)}: {a.Reason}")),
                    verdict == null ? null : string.Join(" | ", verdict.Notes),
                    verdict?.Collections == null ? null : string.Join(" | ", verdict.Collections),
                    Number(verdict?.TradingPost),
                    Number(verdict?.TradingPostSell),
                    Number(verdict?.TradingPostBuy),
                    Number(verdict?.Vendor),
                    Number(verdict?.SalvageEstimate),
                    verdict?.SalvageParts == null ? null : string.Join(" | ", verdict.SalvageParts.Select(Part)),
                    Names(slot.Upgrades),
                    Names(slot.Infusions),
                    item?.ChatLink,
                });
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
        }

        private string Names(List<int> ids) =>
            ids == null || ids.Count == 0 ? null : string.Join(" | ", ids.Select(id => _result.Item(id)?.Name ?? $"#{id}"));

        private static string Part(SalvagePart part)
        {
            string name = part.Name ?? $"#{part.ItemId}";
            if (part.Amount <= 0) return name;
            string amount = part.Amount.ToString("0.###", CultureInfo.InvariantCulture);
            return part.Each == null ? $"{amount} {name}" : $"{amount} {name} at {part.Each}c";
        }

        private static string Number(int? copper) => copper?.ToString(CultureInfo.InvariantCulture);

        private static void Line(StringBuilder text, IEnumerable<string> cells)
        {
            bool first = true;
            foreach (string cell in cells)
            {
                if (!first) text.Append(',');
                first = false;
                if (string.IsNullOrEmpty(cell)) continue;
                if (cell.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) text.Append(cell);
                else text.Append('"').Append(cell.Replace("\"", "\"\"")).Append('"');
            }
            text.Append("\r\n");
        }
    }
}
