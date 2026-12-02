using System;
using System.Collections.Generic;
using System.Linq;
using Blish_HUD;
using Blish_HUD.Controls;
using Bytex.InventoryCleanup.Advice;
using Bytex.InventoryCleanup.UI;
using Bytex.ModuleShared;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoGame.Extended.BitmapFonts;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>What the overlay shows, from the last look at the game.</summary>
    internal sealed class OverlayState
    {
        /// <summary>The markers of every grid shown; none of a grid that's scrolling or being moved, as they'd be in the wrong place.</summary>
        public List<Mark> Marks = new List<Mark>();
        /// <summary>
        /// Where the Display toggle and Refresh buttons go left of, as big as it, in screen pixels: the inventory's Deposit
        /// All Materials button, or the vault's close button; null if it wasn't found.
        /// </summary>
        public System.Drawing.Rectangle? Buttons;
        /// <summary>The window the buttons are in.</summary>
        public WindowKind? ButtonsFor;
        /// <summary>Each grid and a slot around it: the cursor coming in there may scroll, drag or hover, so it's looked at again at once.</summary>
        public List<System.Drawing.Rectangle> GridAreas = new List<System.Drawing.Rectangle>();
    }

    /// <summary>
    /// The markers over the game's inventory slots, drawn in screen pixels (the client area's, as the pictures they're
    /// found in), and the advice line by the cursor while it's over a marked slot. Never takes the mouse: clicks and
    /// drags go to the game.
    /// </summary>
    internal sealed class InventoryOverlay : Control
    {
        private const int LineWidth = 380;
        // A row with coins is at least this tall (their icons); the "?" on an unsure marker sits this far in and up.
        private const int CoinRowHeight = 18, UnsureInset = 3, UnsureRise = 18;
        // The gap between the buttons, as a share of the Deposit All Materials button's size (each button is as big as it).
        private const float Gap = 0.25f;

        private readonly Func<MarkerStyle> _style;
        private readonly Func<bool> _showLine;
        private readonly Func<bool> _hideKeep;
        private readonly Func<bool> _displayOn;
        private readonly Func<bool> _showToggle;

        /// <summary>Set by the watcher; read each frame.</summary>
        public volatile OverlayState State;
        /// <summary>Hidden while the screen is copied (when the game window's own picture can't be had), so the markers aren't in it.</summary>
        public volatile bool HiddenForCapture;

        private long _cursor = long.MinValue;
        private bool _cursorInGrid;
        // The buttons' squares as last placed, in screen pixels; none while they're hidden.
        private volatile System.Drawing.Rectangle[] _buttons = new System.Drawing.Rectangle[0];
        // The advice line, worked out once while the same marker is hovered.
        private Mark _lineFor;
        private List<(string text, BitmapFont font, Color color, int? coins)> _lines;
        private int _lineWidth, _lineHeight;

        /// <summary>The cursor came over a window's grid (<see cref="OverlayState.GridAreas"/>). On the update thread.</summary>
        public event Action CursorNearGrid;

        /// <summary>
        /// Where the buttons are drawn (screen pixels), for a screen copy to leave them out of: they stay shown, as
        /// hiding them for each copy made them blink.
        /// </summary>
        public System.Drawing.Rectangle[] ButtonsPlaced => _buttons;

        /// <summary>The cursor in the overlay's pixels (the markers' own), as of the last frame; safe to read off the update thread. Null before the first frame.</summary>
        public System.Drawing.Point? Cursor
        {
            get
            {
                long packed = System.Threading.Interlocked.Read(ref _cursor);
                return packed == long.MinValue ? (System.Drawing.Point?)null : new System.Drawing.Point((int)(packed >> 32), (int)packed);
            }
        }

        /// <summary>
        /// The buttons beside the game's Deposit All Materials button (or the vault's close button), placed each frame
        /// from <see cref="State"/>: the Display toggle right by it, whenever it's found and the toggle is wanted; Refresh left of that (or in its
        /// place), while the display is on. All three the same size.
        /// </summary>
        public DisplayToggleButton Toggle;
        public RefreshButton Refresh;

        public InventoryOverlay(Func<MarkerStyle> style, Func<bool> showLine, Func<bool> hideKeep, Func<bool> displayOn, Func<bool> showToggle)
        {
            _style = style;
            _showLine = showLine;
            _hideKeep = hideKeep;
            _displayOn = displayOn;
            _showToggle = showToggle;
            ZIndex = -10; // under Blish HUD's own windows
            SpriteBatchParameters = new SpriteBatchParameters(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
                null, null, null, Matrix.Identity);
        }

        protected override CaptureType CapturesInput() => CaptureType.None;

        public override void DoUpdate(GameTime gameTime)
        {
            base.DoUpdate(gameTime);
            var screen = GameService.Graphics.SpriteScreen.Size;
            if (Size != screen) Size = screen;
            if (Location != Point.Zero) Location = Point.Zero;
            var mouse = Microsoft.Xna.Framework.Input.Mouse.GetState();
            System.Threading.Interlocked.Exchange(ref _cursor, ((long)mouse.X << 32) | (uint)mouse.Y);

            var state = State;
            var placed = new List<System.Drawing.Rectangle>(2);
            if (state?.Buttons is System.Drawing.Rectangle d && d.Width > 0)
            {
                int gap = (int)Math.Round(d.Width * Gap);
                var next = new System.Drawing.Rectangle(d.X - gap - d.Width, d.Y, d.Width, d.Height);
                if (_showToggle())
                {
                    Toggle?.Place(next);
                    placed.Add(next);
                    next.X -= gap + d.Width;
                }
                else Toggle?.Place(null);
                bool refresh = _displayOn();
                Refresh?.Place(refresh ? next : (System.Drawing.Rectangle?)null);
                if (refresh) placed.Add(next);
            }
            else
            {
                Toggle?.Place(null);
                Refresh?.Place(null);
            }
            _buttons = placed.ToArray();

            bool inGrid = state != null && state.GridAreas.Any(area => area.Contains(mouse.X, mouse.Y));
            if (inGrid && !_cursorInGrid) CursorNearGrid?.Invoke();
            _cursorInGrid = inGrid;
        }

        protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
        {
            var state = State;
            if (state == null || HiddenForCapture || state.Marks.Count == 0 || !_displayOn()) return;
            var pixel = ContentService.Textures.Pixel;
            var style = _style();
            bool hideKeep = _hideKeep();
            var mouse = Microsoft.Xna.Framework.Input.Mouse.GetState();
            Mark hovered = null;
            // Made once a frame, not once a marker.
            Action<Rectangle, Color> fill = (r, c) => spriteBatch.Draw(pixel, r, c);
            Action<string, BitmapFont, Rectangle, Color> text = (t, font, box, c) =>
            {
                var size = font.MeasureString(t);
                spriteBatch.DrawString(font, t, new Vector2((int)(box.X + (box.Width - size.Width) / 2), (int)(box.Y + (box.Height - size.Height) / 2)), c);
            };

            foreach (var mark in state.Marks)
            {
                var advice = mark.Verdict.Advice;
                if (hideKeep && !Advices.IsAction(advice)) continue;
                var rect = new Rectangle(mark.Bounds.X, mark.Bounds.Y, mark.Bounds.Width, mark.Bounds.Height);
                if (rect.Contains(mouse.X, mouse.Y)) hovered = mark;
                var color = mark.Unsure ? Color.White : Advices.ColorOf(advice);
                Markers.Draw(style, rect, color, mark.Unsure ? "" : Advices.Glyph(advice), fill, text);
                if (mark.Unsure) DrawText(spriteBatch, "?", GameService.Content.DefaultFont14, new Vector2(rect.X + UnsureInset, rect.Bottom - UnsureRise), Color.White);
            }

            if (hovered != null && _showLine()) DrawAdviceLine(spriteBatch, pixel, hovered);
        }

        /// <summary>
        /// The advice by the cursor where Wiki Search's hint goes (below and right of it), below any module's hint
        /// while one is shown.
        /// </summary>
        private void DrawAdviceLine(SpriteBatch spriteBatch, Texture2D pixel, Mark mark)
        {
            if (mark != _lineFor) LayOutAdviceLine(mark);
            var lines = _lines;
            int width = _lineWidth, height = _lineHeight;
            // Placed in UI units, as the hints are; drawn in screen pixels.
            float scale = GameService.Graphics.UIScaleMultiplier;
            var at = HintBox.NearCursorAfterHints(new Point((int)Math.Ceiling(width / scale), (int)Math.Ceiling(height / scale)));
            int x = (int)Math.Round(at.X * scale), y = (int)Math.Round(at.Y * scale);
            var box = new Rectangle(x, y, width, height);
            spriteBatch.Draw(pixel, box, Color.Black * 0.85f);
            Markers.Frame(box, lines[0].color * 0.8f, 1, (r, c) => spriteBatch.Draw(pixel, r, c));
            int top = y + 5;
            foreach (var line in lines)
            {
                int lineHeight = LineHeight(line);
                DrawText(spriteBatch, line.text, line.font, new Vector2(x + 8, top + (lineHeight - line.font.LineHeight) / 2), line.color);
                if (line.coins is int copper)
                    Coins.DrawAt(spriteBatch, line.font, copper, new Point(x + width - 8 - Coins.Measure(line.font, copper), top), lineHeight);
                top += lineHeight;
            }
        }

        private static int LineHeight((string text, BitmapFont font, Color color, int? coins) l) =>
            l.coins != null ? Math.Max(l.font.LineHeight, CoinRowHeight) : l.font.LineHeight;

        /// <summary>The advice line's rows (wrapped) and size, kept while the same marker is hovered.</summary>
        private void LayOutAdviceLine(Mark mark)
        {
            var verdict = mark.Verdict;
            var title = GameService.Content.DefaultFont16;
            var body = GameService.Content.DefaultFont14;
            var small = GameService.Content.DefaultFont12;
            var lines = new List<(string text, BitmapFont font, Color color, int? coins)>();
            if (mark.Unsure)
            {
                lines.Add((mark.Name != null ? "Check: looks like " + mark.Name : "Check", title, Color.White, null));
                foreach (string row in LinesControl.Wrap("Items that look like this have different advice. Hover it in the Inventory Cleanup window to see which.", small, LineWidth - 16))
                    lines.Add((row, small, Color.LightGray, null));
            }
            else
            {
                lines.Add((Advices.Label(verdict.Advice) + (verdict.Chosen ? " (your choice)" : ""), title, Advices.ColorOf(verdict.Advice), null));
                foreach (string row in LinesControl.Wrap(verdict.Reason, body, LineWidth - 16)) lines.Add((row, body, Color.White, null));
                if (verdict.TradingPost is int tp) lines.Add(("Trading Post, after fees", body, Color.LightGray, tp));
                if (verdict.Vendor is int vendor) lines.Add(("Merchant", body, Color.LightGray, vendor));
                if (verdict.SalvageEstimate is int salvage) lines.Add(("Salvage, about", body, Color.LightGray, salvage));
                if (mark.Moved) lines.Add(("Moved since the API's last update.", small, Color.LightGray, null));
            }

            _lines = lines;
            _lineWidth = (int)Math.Min(LineWidth, lines.Max(l => l.font.MeasureString(l.text).Width + (l.coins is int c ? Coins.Measure(l.font, c) + 12 : 0)) + 16);
            _lineHeight = lines.Sum(LineHeight) + 10;
            _lineFor = mark;
        }

        private static void DrawText(SpriteBatch spriteBatch, string text, BitmapFont font, Vector2 at, Color color)
        {
            spriteBatch.DrawString(font, text, at + Vector2.One, Color.Black * 0.8f);
            spriteBatch.DrawString(font, text, at, color);
        }

    }
}
