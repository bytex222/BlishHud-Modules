using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Blish_HUD;
using Blish_HUD.Content;
using Blish_HUD.Controls;
using Bytex.InventoryCleanup.Advice;
using Bytex.InventoryCleanup.Data;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoGame.Extended.BitmapFonts;

namespace Bytex.InventoryCleanup.UI
{
    /// <summary>The colours the game gives item names by rarity.</summary>
    internal static class Rarity
    {
        private static readonly Dictionary<string, Color> Colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            ["Junk"] = new Color(0xAA, 0xAA, 0xAA),
            ["Basic"] = new Color(0xFF, 0xFF, 0xFF),
            ["Fine"] = new Color(0x62, 0xA4, 0xDA),
            ["Masterwork"] = new Color(0x1A, 0x93, 0x06),
            ["Rare"] = new Color(0xFC, 0xD0, 0x0B),
            ["Exotic"] = new Color(0xFF, 0xA4, 0x05),
            ["Ascended"] = new Color(0xFB, 0x3E, 0x8D),
            ["Legendary"] = new Color(0x97, 0x4E, 0xFF),
        };

        public static Color ColorOf(string rarity) => rarity != null && Colors.TryGetValue(rarity, out var color) ? color : Color.White;
    }

    /// <summary>Gold, silver and copper icons, for drawing prices as the game does.</summary>
    internal static class Coins
    {
        // /v2/files ui_coin_gold, ui_coin_silver and ui_coin_copper. Kept: Blish HUD holds asset textures weakly.
        private static readonly AsyncTexture2D Gold = AsyncTexture2D.FromAssetId(156904);
        private static readonly AsyncTexture2D Silver = AsyncTexture2D.FromAssetId(156907);
        private static readonly AsyncTexture2D Copper = AsyncTexture2D.FromAssetId(156902);

        private const int IconSize = 16;

        /// <summary>The coins' width when drawn.</summary>
        public static int Measure(BitmapFont font, int copper) => Parts(copper).Sum(p => (int)font.MeasureString(p.amount).Width + 2 + IconSize + 5);

        /// <summary>Draws "1 [gold] 20 [silver] 33 [copper]", leaving out zero amounts above copper, from the left of <paramref name="at"/>.</summary>
        public static void Draw(SpriteBatch spriteBatch, Control control, BitmapFont font, int copper, Point at, int height)
        {
            int x = at.X;
            foreach (var (amount, icon) in Parts(copper))
            {
                int width = (int)font.MeasureString(amount).Width;
                spriteBatch.DrawStringOnCtrl(control, amount, font, new Rectangle(x, at.Y, width + 4, height), Color.White,
                    false, HorizontalAlignment.Left, VerticalAlignment.Middle);
                x += width + 2;
                spriteBatch.DrawOnCtrl(control, icon, new Rectangle(x, at.Y + (height - IconSize) / 2, IconSize, IconSize));
                x += IconSize + 5;
            }
        }

        /// <summary>As <see cref="Draw"/>, straight into a sprite batch in its own coordinates (the inventory overlay's screen pixels).</summary>
        public static void DrawAt(SpriteBatch spriteBatch, BitmapFont font, int copper, Point at, int height)
        {
            int x = at.X;
            foreach (var (amount, icon) in Parts(copper))
            {
                var size = font.MeasureString(amount);
                var textAt = new Vector2(x, at.Y + (int)((height - size.Height) / 2));
                spriteBatch.DrawString(font, amount, textAt + Vector2.One, Color.Black * 0.8f);
                spriteBatch.DrawString(font, amount, textAt, Color.White);
                x += (int)size.Width + 2;
                spriteBatch.Draw(icon.Texture, new Rectangle(x, at.Y + (height - IconSize) / 2, IconSize, IconSize), Color.White);
                x += IconSize + 5;
            }
        }

        private static IEnumerable<(string amount, AsyncTexture2D icon)> Parts(int copper)
        {
            if (copper >= 10000) yield return ((copper / 10000).ToString("N0", CultureInfo.CurrentCulture), Gold);
            if (copper >= 100) yield return ((copper / 100 % 100).ToString(CultureInfo.CurrentCulture), Silver);
            yield return ((copper % 100).ToString(CultureInfo.CurrentCulture), Copper);
        }
    }

    /// <summary>One line of <see cref="LinesControl"/>: wrapped text, coins with a label, or a separator.</summary>
    internal sealed class Line
    {
        public string Text = "";
        public BitmapFont Font = GameService.Content.DefaultFont14;
        public Color Color = Color.White;
        /// <summary>Coins after the text, in copper.</summary>
        public int? Coins;
        public bool Separator;
        public int SpaceBefore;
        /// <summary>An icon before the first line of text.</summary>
        public AsyncTexture2D Icon;
        public int IconSize = 40;
    }

    /// <summary>Lines of text drawn in one control, wrapped to its width, sized to fit: a tooltip's or a card's text.</summary>
    internal sealed class LinesControl : Control
    {
        private const int IconGap = 8;

        private sealed class Placed
        {
            public Line Line;
            public int Top, Height;
            public List<string> Rows = new List<string>();
        }

        private readonly List<Placed> _placed = new List<Placed>();

        public LinesControl(IEnumerable<Line> lines, int width)
        {
            Width = width;
            int y = 0;
            foreach (var line in lines)
            {
                if (_placed.Count > 0) y += line.SpaceBefore;
                var placed = new Placed { Line = line, Top = y };
                if (line.Separator) placed.Height = 9;
                else
                {
                    int left = line.Icon != null ? line.IconSize + IconGap : 0;
                    int right = width - (line.Coins is int c ? global::Bytex.InventoryCleanup.UI.Coins.Measure(line.Font, c) + 6 : 0);
                    placed.Rows = Wrap(line.Text, line.Font, Math.Max(40, right - left));
                    int textHeight = placed.Rows.Count * line.Font.LineHeight;
                    placed.Height = Math.Max(line.Icon != null ? line.IconSize : 0, textHeight);
                }
                _placed.Add(placed);
                y += placed.Height;
            }
            Height = y;
        }

        protected override CaptureType CapturesInput() => CaptureType.None;

        protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
        {
            foreach (var placed in _placed)
            {
                var line = placed.Line;
                if (line.Separator)
                {
                    spriteBatch.DrawOnCtrl(this, ContentService.Textures.Pixel, new Rectangle(0, placed.Top + 4, Width, 1), Color.White * 0.2f);
                    continue;
                }
                int left = 0;
                if (line.Icon != null)
                {
                    spriteBatch.DrawOnCtrl(this, line.Icon, new Rectangle(0, placed.Top, line.IconSize, line.IconSize));
                    left = line.IconSize + IconGap;
                }
                int textHeight = placed.Rows.Count * line.Font.LineHeight;
                int y = placed.Top + (placed.Height - textHeight) / 2;
                foreach (string row in placed.Rows)
                {
                    spriteBatch.DrawStringOnCtrl(this, row, line.Font, new Rectangle(left, y, Width - left, line.Font.LineHeight), line.Color,
                        false, HorizontalAlignment.Left, VerticalAlignment.Top);
                    y += line.Font.LineHeight;
                }
                if (line.Coins is int copper)
                {
                    int width = global::Bytex.InventoryCleanup.UI.Coins.Measure(line.Font, copper);
                    global::Bytex.InventoryCleanup.UI.Coins.Draw(spriteBatch, this, line.Font, copper,
                        new Point(Width - width, placed.Top), Math.Max(line.Font.LineHeight, 18));
                }
            }
        }

        /// <summary>Words packed into rows no wider than <paramref name="width"/>; a word too long for a row gets one of its own.</summary>
        public static List<string> Wrap(string text, BitmapFont font, int width)
        {
            var rows = new List<string>();
            foreach (string paragraph in (text ?? "").Split('\n'))
            {
                string row = "";
                foreach (string word in paragraph.Split(' '))
                {
                    string longer = row.Length == 0 ? word : row + " " + word;
                    if (row.Length > 0 && font.MeasureString(longer).Width > width)
                    {
                        rows.Add(row);
                        row = word;
                    }
                    else row = longer;
                }
                rows.Add(row);
            }
            return rows;
        }
    }

    /// <summary>The tooltip of an item in a slot: the item, the advice and why, its prices, and where else it is.</summary>
    internal static class ItemTooltip
    {
        public const int Width = 340;

        /// <param name="where">
        /// The search's lines saying where the item is (every place of a merged result, the gear an upgrade is in), in
        /// place of the slot's own place and the "Also in" line; null for those.
        /// </param>
        /// <param name="showAdvice">Off: the advice, its reason and notes are left out (the Search's Show Advice by the
        /// Cursor); the prices stay.</param>
        public static Tooltip Create(Slot slot, CleanupResult result, Func<int, AsyncTexture2D> iconOf, IEnumerable<Line> where = null,
            bool showAdvice = true)
        {
            var tooltip = new CursorTooltip();
            _ = new LinesControl(Lines(slot, result, iconOf, where?.ToList(), showAdvice), Width) { Parent = tooltip };
            return tooltip;
        }

        public static IEnumerable<Line> Lines(Slot slot, CleanupResult result, Func<int, AsyncTexture2D> iconOf, List<Line> where = null,
            bool showAdvice = true)
        {
            var item = result.Item(slot.ItemId);
            var verdict = slot.Verdict;
            var content = GameService.Content;

            yield return new Line
            {
                Text = item?.Name ?? $"Item {slot.ItemId}",
                Font = content.DefaultFont18,
                Color = Rarity.ColorOf(item?.Rarity),
                Icon = iconOf(slot.ItemId),
            };
            string kind = item == null ? "" : $"{item.Rarity} {ItemSearch.Spaced(item.Details?.Type is string d && d != "Default" && d != "None" ? d : item.Type)}";
            // A bag always says how big it is: "Basic Bag – 20 Slots".
            if (item?.Type == "Bag" && item.Details?.Size is int size) kind += $" – {size} {(size == 1 ? "Slot" : "Slots")}";
            yield return new Line
            {
                Text = (slot.Count > 1 ? $"{slot.Count:N0} × " : "") + kind + (item?.Level > 0 ? $", level {item.Level}" : ""),
                Color = Color.LightGray,
                SpaceBefore = 2,
            };
            if (Bindings.Text(slot, item) is string binding)
                yield return new Line { Text = binding, Color = Color.LightGray };
            if (where != null)
                foreach (var line in where) yield return line;
            else yield return new Line { Text = slot.WhereText, Color = Color.LightGray, Font = content.DefaultFont14 };
            if (slot.Tabs != null && slot.Tabs.Count > 0)
                yield return new Line { Text = $"Equipment {(slot.Tabs.Count == 1 ? "template" : "templates")} {string.Join(", ", slot.Tabs)}", Color = Color.LightGray, Font = content.DefaultFont14 };

            if (verdict != null)
            {
                if (showAdvice)
                {
                    yield return new Line { Separator = true, SpaceBefore = 4 };
                    yield return new Line
                    {
                        Text = Advices.Label(verdict.Advice) + (verdict.Chosen ? " (your choice)" : ""),
                        Font = content.DefaultFont16,
                        Color = Advices.ColorOf(verdict.Advice),
                    };
                    if (!string.IsNullOrEmpty(verdict.Reason)) yield return new Line { Text = verdict.Reason, SpaceBefore = 2 };
                    // Other advice that also fits, each with its reason.
                    foreach (var also in verdict.Also)
                    {
                        yield return new Line { Text = "Or: " + Advices.Label(also.Advice), Font = content.DefaultFont16, Color = Advices.ColorOf(also.Advice), SpaceBefore = 6 };
                        if (!string.IsNullOrEmpty(also.Reason)) yield return new Line { Text = also.Reason, SpaceBefore = 2 };
                    }
                    foreach (string note in verdict.Notes) yield return new Line { Text = note, Color = new Color(0xD0, 0xC8, 0xB0), SpaceBefore = 4 };
                }

                if (verdict.Vendor != null || verdict.TradingPost != null || verdict.SalvageEstimate != null)
                {
                    yield return new Line { Separator = true, SpaceBefore = 4 };
                    if (verdict.TradingPost is int tp) yield return new Line { Text = "Trading Post (After Fees)", Coins = tp, Color = Color.LightGray };
                    if (verdict.TradingPostSell is int sell) yield return new Line { Text = "Trading Post (Sell Listing)", Coins = sell, Color = Color.LightGray };
                    if (verdict.TradingPostBuy is int buy) yield return new Line { Text = "Trading Post (Buy Order)", Coins = buy, Color = Color.LightGray };
                    if (verdict.Vendor is int vendor) yield return new Line { Text = "Vendor", Coins = vendor, Color = Color.LightGray };
                    if (verdict.SalvageEstimate is int salvage)
                    {
                        yield return new Line { Text = "Salvage (Estimate)", Coins = salvage, Color = Color.LightGray };
                        foreach (var line in SalvageLines(verdict.SalvageParts, result, iconOf)) yield return line;
                    }
                    if (slot.Count > 1 && (verdict.TradingPost ?? verdict.Vendor) is int each)
                        yield return new Line { Text = $"All {slot.Count:N0}", Coins = each * slot.Count, Color = Color.LightGray };
                }
            }

            else if (showAdvice && Advices.IsEquipped(slot))
            {
                yield return new Line { Separator = true, SpaceBefore = 4 };
                yield return new Line { Text = Advices.Label(AdviceKind.Equipped), Font = content.DefaultFont16, Color = Advices.ColorOf(AdviceKind.Equipped) };
                yield return new Line
                {
                    Text = slot.Parent != null ? "It's in gear a character has equipped. Nothing is advised on equipped items."
                        : "A character has it equipped. Nothing is advised on equipped items.",
                    SpaceBefore = 2,
                };
            }

            if (where != null) yield break;
            var elsewhere = result.Account.AllSlots.Where(s => s.ItemId == slot.ItemId && s != slot && s.Count > 0)
                .GroupBy(s => s.Place.Name).Select(g => $"{g.Key} ({g.Sum(s => s.Count):N0})").ToList();
            if (elsewhere.Count > 0)
                yield return new Line { Text = "Also in: " + string.Join(", ", elsewhere.Take(6)) + (elsewhere.Count > 6 ? ", …" : ""), Font = content.DefaultFont14, Color = Color.LightGray, SpaceBefore = 6 };
        }

        /// <summary>
        /// What one salvage gives on average, each counted material with its share's value ("0.88 × Glob of
        /// Ectoplasm"), then what else it can give, not counted.
        /// </summary>
        private static IEnumerable<Line> SalvageLines(List<SalvagePart> parts, CleanupResult result, Func<int, AsyncTexture2D> iconOf)
        {
            if (parts == null) yield break;
            var font = GameService.Content.DefaultFont14;
            foreach (var part in parts.Where(p => p.Each != null))
                yield return new Line
                {
                    Text = $"{part.Amount.ToString("0.##", CultureInfo.CurrentCulture)} × {part.Name}",
                    Coins = (int)Math.Round(part.Each.Value * part.Amount),
                    Font = font, Color = Color.LightGray, SpaceBefore = 2,
                    Icon = part.ItemId > 0 && result.Item(part.ItemId) != null ? iconOf(part.ItemId) : null, IconSize = 20,
                };
            var others = parts.Where(p => p.Each == null).Select(p => p.Name).Distinct().ToList();
            if (others.Count > 0)
                yield return new Line
                {
                    Text = "Can also give: " + string.Join(", ", others.Take(6)) + (others.Count > 6 ? ", …" : ""),
                    Font = font, Color = Color.LightGray, SpaceBefore = 2,
                };
        }
    }

    /// <summary>
    /// A tooltip kept where Wiki Search's hint goes (below and right of the cursor, flipped at the screen's edges), not
    /// above it where Blish HUD puts its tooltips, and below any module's hint while one is shown. Blish HUD moves it on
    /// every mouse move and update; each move is put back at once, so it's never drawn anywhere else.
    /// </summary>
    internal sealed class CursorTooltip : Tooltip
    {
        /// <summary>
        /// The Tooltip Offset setting: the space between the cursor and the window's tooltips and the overlay's advice
        /// line, in UI units. Set by the module while it's loaded.
        /// </summary>
        public static Func<int> Offset = () => ModuleShared.HintBox.CursorOffset;

        private bool _placing;

        private void Place()
        {
            if (_placing) return;
            _placing = true;
            try { Location = ModuleShared.HintBox.NearCursorAfterHints(Size, Offset()); }
            finally { _placing = false; }
        }

        protected override void OnMoved(MovedEventArgs e)
        {
            Place();
            base.OnMoved(e);
        }

        protected override void OnResized(ResizedEventArgs e)
        {
            base.OnResized(e);
            Place();
        }

        public override void UpdateContainer(GameTime gameTime)
        {
            base.UpdateContainer(gameTime);
            if (Visible) Place();
        }
    }
}
