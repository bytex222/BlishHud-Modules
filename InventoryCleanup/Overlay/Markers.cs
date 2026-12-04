using System;
using System.ComponentModel;
using Blish_HUD;
using Microsoft.Xna.Framework;
using MonoGame.Extended.BitmapFonts;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>How a slot's advice is drawn, over the game's inventory or in the Inventory Cleanup window.</summary>
    internal enum MarkerStyle
    {
        [Description("Border and Mark")] BorderAndMark,
        [Description("Border")] Border,
        [Description("Dot")] Dot,
        [Description("Tint")] Tint,
        /// <summary>No marker: the slot is left as the game draws it (hovering it still shows the advice line, if on).</summary>
        [Description("Off")] Off,
    }

    /// <summary>
    /// Draws one slot's marker in any <see cref="MarkerStyle"/>, sized from the slot, through the caller's own drawing
    /// (the overlay draws in screen pixels, the window's grid on its control), so both look alike at any size.
    /// </summary>
    internal static class Markers
    {
        /// <param name="fill">Fills a rectangle with a colour.</param>
        /// <param name="text">Draws text centred in a rectangle.</param>
        public static void Draw(MarkerStyle style, Rectangle rect, Color color, string glyph,
            Action<Rectangle, Color> fill, Action<string, BitmapFont, Rectangle, Color> text)
        {
            switch (style)
            {
                case MarkerStyle.Off:
                    break;
                case MarkerStyle.Tint:
                    fill(rect, color * 0.3f);
                    Frame(rect, color, 1, fill);
                    break;
                case MarkerStyle.Dot:
                    // A coloured circle in the slot's top left corner, as MetaForge's Inventory Cleanup marks items
                    // (but left, clear of the stack count the game draws top right).
                    int radius = Math.Max(4, rect.Width / 8);
                    int inset = Math.Max(2, rect.Width / 21);
                    var centre = new Point(rect.X + inset + radius + 1, rect.Y + inset + radius + 1);
                    Disc(centre, radius + 1, Color.Black * 0.8f, fill);
                    Disc(centre, radius, color, fill);
                    break;
                case MarkerStyle.BorderAndMark:
                    // As the window first drew it: a border and the advice's letter in a box in the bottom left
                    // corner, scaled from 42 px slots.
                    Frame(rect, color, Math.Max(2, (int)Math.Round(rect.Width / 21f)), fill);
                    if (string.IsNullOrEmpty(glyph)) break;
                    int width = Math.Max(18, rect.Width * 18 / 42), height = Math.Max(15, rect.Width * 15 / 42);
                    var box = new Rectangle(rect.X, rect.Bottom - height, width, height);
                    fill(box, color);
                    var content = GameService.Content;
                    var font = height >= 26 ? content.DefaultFont18 : height >= 22 ? content.DefaultFont16
                        : height >= 18 ? content.DefaultFont14 : content.DefaultFont12;
                    text(glyph, font, box, Color.Black);
                    break;
                default:
                    Frame(rect, color, Math.Max(2, rect.Width / 18), fill);
                    break;
            }
        }

        public static void Frame(Rectangle rect, Color color, int thickness, Action<Rectangle, Color> fill)
        {
            fill(new Rectangle(rect.X, rect.Y, rect.Width, thickness), color);
            fill(new Rectangle(rect.X, rect.Bottom - thickness, rect.Width, thickness), color);
            fill(new Rectangle(rect.X, rect.Y + thickness, thickness, rect.Height - 2 * thickness), color);
            fill(new Rectangle(rect.Right - thickness, rect.Y + thickness, thickness, rect.Height - 2 * thickness), color);
        }

        /// <summary>A filled circle, one pixel row at a time.</summary>
        private static void Disc(Point centre, int radius, Color color, Action<Rectangle, Color> fill)
        {
            for (int dy = -radius; dy < radius; dy++)
            {
                float y = dy + 0.5f;
                int half = (int)Math.Round(Math.Sqrt(radius * radius - y * y));
                if (half > 0) fill(new Rectangle(centre.X - half, centre.Y + dy, half * 2, 1), color);
            }
        }
    }
}
