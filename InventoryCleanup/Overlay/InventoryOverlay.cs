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
    /// <summary>How a slot's advice is drawn over the game's inventory.</summary>
    internal enum MarkerStyle
    {
        [Description("Border")] Border,
        [Description("Corner")] Corner,
        [Description("Tint")] Tint,
    }

    /// <summary>What the overlay shows, from the last look at the game.</summary>
    internal sealed class OverlayState
    {
        public List<Mark> Marks = new List<Mark>();
        /// <summary>The inventory is scrolling or being moved: the markers would be in the wrong place, so none are drawn.</summary>
        public bool Moving;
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
                if (advice == AdviceKind.NoAdvice || hideKeep && advice == AdviceKind.Keep) continue;
                var rect = new Rectangle(mark.Bounds.X, mark.Bounds.Y, mark.Bounds.Width, mark.Bounds.Height);
                if (rect.Contains(mouse.X, mouse.Y)) hovered = mark;
                var color = mark.Unsure ? Color.White : Advices.ColorOf(advice);
                float alpha = advice == AdviceKind.Keep ? 0.45f : 1;
                int thickness = Math.Max(2, rect.Width / 18);

                switch (style)
                {
                    case MarkerStyle.Tint:
                        spriteBatch.Draw(pixel, rect, color * 0.3f * alpha);
                        Frame(spriteBatch, pixel, rect, color * alpha, 1);
                        break;
                    case MarkerStyle.Corner:
                        int corner = Math.Max(8, rect.Width / 3);
                        spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Bottom - corner, corner, corner), color * alpha);
                        Frame(spriteBatch, pixel, new Rectangle(rect.X, rect.Bottom - corner, corner, corner), Color.Black * 0.6f, 1);
                        break;
                    default:
                        Frame(spriteBatch, pixel, rect, color * alpha, thickness);
                        break;
                }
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
            string heading = mark.Unsure ? "Check: looks like " + mark.Name : $"{Advices.Label(verdict.Advice)}" + (mark.Name != null ? $": {mark.Name}" : "");
            var lines = new List<(string text, BitmapFont font, Color color)> { (heading, title, mark.Unsure ? Color.White : Advices.ColorOf(verdict.Advice)) };
            if (!mark.Unsure)
            {
                foreach (string row in LinesControl.Wrap(verdict.Reason, body, LineWidth - 16)) lines.Add((row, body, Color.White));
                if (mark.Moved) lines.Add(("Moved since the API's last update.", GameService.Content.DefaultFont12, Color.LightGray));
            }
            else lines.Add(("These look alike but have different advice. Hover it in the Inventory Cleanup window to see which.", GameService.Content.DefaultFont12, Color.LightGray));

            int width = (int)Math.Min(LineWidth, lines.Max(l => l.font.MeasureString(l.text).Width) + 16);
            int height = lines.Sum(l => l.font.LineHeight) + 10;
            var screen = GameService.Graphics.SpriteScreen;
            int x = Math.Max(4, mouseX - width - 18);
            int y = Math.Max(4, mouseY - height - 10);
            var box = new Rectangle(x, y, width, height);
            spriteBatch.Draw(pixel, box, Color.Black * 0.85f);
            Frame(spriteBatch, pixel, box, lines[0].color * 0.8f, 1);
            int top = y + 5;
            foreach (var (text, font, color) in lines)
            {
                DrawText(spriteBatch, text, font, new Vector2(x + 8, top), color);
                top += font.LineHeight;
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
