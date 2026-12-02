using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Blish_HUD;
using Blish_HUD.Controls;
using Bytex.InventoryCleanup.Advice;
using Bytex.InventoryCleanup.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoGame.Extended.BitmapFonts;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>What the overlay shows, from the last look at the game.</summary>
    internal sealed class OverlayState
    {
        public List<Mark> Marks = new List<Mark>();
        /// <summary>The inventory is scrolling or being moved: the markers would be in the wrong place, so none are drawn.</summary>
        public bool Moving;
        /// <summary>The game's Deposit All Materials button, in screen pixels, if it was found: the Refresh button goes left of it.</summary>
        public System.Drawing.Rectangle? Deposit;
    }

    /// <summary>
    /// The markers over the game's inventory slots, drawn in screen pixels (the client area's, as the pictures they're
    /// found in), and the advice line by the cursor while it's over a marked slot. Never takes the mouse: clicks and
    /// drags go to the game.
    /// </summary>
    internal sealed class InventoryOverlay : Control
    {
        private const int LineWidth = 380;

        private readonly Func<MarkerStyle> _style;
        private readonly Func<bool> _showLine;
        private readonly Func<bool> _hideKeep;

        /// <summary>Set by the watcher; read each frame.</summary>
        public volatile OverlayState State;
        /// <summary>Hidden while the screen is copied (when the game window's own picture can't be had), so the markers aren't in it.</summary>
        public volatile bool HiddenForCapture;

        private long _cursor = long.MinValue;

        /// <summary>The cursor in the overlay's pixels (the markers' own), as of the last frame; safe to read off the update thread. Null before the first frame.</summary>
        public System.Drawing.Point? Cursor
        {
            get
            {
                long packed = System.Threading.Interlocked.Read(ref _cursor);
                return packed == long.MinValue ? (System.Drawing.Point?)null : new System.Drawing.Point((int)(packed >> 32), (int)packed);
            }
        }

        /// <summary>The Refresh button shown beside the game's Deposit All Materials button; placed each frame from <see cref="State"/>.</summary>
        public RefreshButton Button;

        public InventoryOverlay(Func<MarkerStyle> style, Func<bool> showLine, Func<bool> hideKeep)
        {
            _style = style;
            _showLine = showLine;
            _hideKeep = hideKeep;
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
            Button?.Place(state == null || state.Moving || HiddenForCapture ? null : state.Deposit);
        }

        protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
        {
            var state = State;
            if (state == null || state.Moving || HiddenForCapture || state.Marks.Count == 0) return;
            var pixel = ContentService.Textures.Pixel;
            var style = _style();
            bool hideKeep = _hideKeep();
            var mouse = Microsoft.Xna.Framework.Input.Mouse.GetState();
            Mark hovered = null;

            foreach (var mark in state.Marks)
            {
                var advice = mark.Verdict.Advice;
                if (hideKeep && !Advices.IsAction(advice)) continue;
                var rect = new Rectangle(mark.Bounds.X, mark.Bounds.Y, mark.Bounds.Width, mark.Bounds.Height);
                if (rect.Contains(mouse.X, mouse.Y)) hovered = mark;
                var color = mark.Unsure ? Color.White : Advices.ColorOf(advice);
                Markers.Draw(style, rect, color, mark.Unsure ? "" : Advices.Glyph(advice),
                    (r, c) => spriteBatch.Draw(pixel, r, c),
                    (t, font, box, c) =>
                    {
                        var size = font.MeasureString(t);
                        spriteBatch.DrawString(font, t, new Vector2((int)(box.X + (box.Width - size.Width) / 2), (int)(box.Y + (box.Height - size.Height) / 2)), c);
                    });
                if (mark.Unsure) DrawText(spriteBatch, "?", GameService.Content.DefaultFont14, new Vector2(rect.X + 3, rect.Bottom - 18), Color.White);
            }

            if (hovered != null && _showLine()) DrawAdviceLine(spriteBatch, pixel, hovered, mouse.X, mouse.Y);
        }

        /// <summary>
        /// The advice by the cursor, left of and above it, so the game's own tooltip (right of and below it) stays clear.
        /// </summary>
        private void DrawAdviceLine(SpriteBatch spriteBatch, Texture2D pixel, Mark mark, int mouseX, int mouseY)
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

            int LineHeight((string text, BitmapFont font, Color color, int? coins) l) => l.coins != null ? Math.Max(l.font.LineHeight, 18) : l.font.LineHeight;
            int width = (int)Math.Min(LineWidth, lines.Max(l => l.font.MeasureString(l.text).Width + (l.coins is int c ? Coins.Measure(l.font, c) + 12 : 0)) + 16);
            int height = lines.Sum(LineHeight) + 10;
            int x = Math.Max(4, mouseX - width - 18);
            int y = Math.Max(4, mouseY - height - 10);
            var box = new Rectangle(x, y, width, height);
            spriteBatch.Draw(pixel, box, Color.Black * 0.85f);
            Frame(spriteBatch, pixel, box, lines[0].color * 0.8f, 1);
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

        private static void DrawText(SpriteBatch spriteBatch, string text, BitmapFont font, Vector2 at, Color color)
        {
            spriteBatch.DrawString(font, text, at + Vector2.One, Color.Black * 0.8f);
            spriteBatch.DrawString(font, text, at, color);
        }

        private static void Frame(SpriteBatch spriteBatch, Texture2D pixel, Rectangle rect, Color color, int thickness)
        {
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Y, rect.Width, thickness), color);
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Bottom - thickness, rect.Width, thickness), color);
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Y, thickness, rect.Height), color);
            spriteBatch.Draw(pixel, new Rectangle(rect.Right - thickness, rect.Y, thickness, rect.Height), color);
        }
    }
}
