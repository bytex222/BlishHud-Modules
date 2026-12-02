using System;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// Finds the inventory's Deposit All Materials button (the picture is the game's own, asset 2338897, transparent
    /// around its hexagon so the background doesn't count) in the row of icons at the window's top right. It's looked
    /// for only in a strip right of the emblem (<see cref="InventorySpot.DepositStrip"/>), which is quick, and keeps the
    /// icons elsewhere on screen out of it. No Blish HUD calls.
    /// </summary>
    internal static class DepositButton
    {
        // The button scores near 0 with the inventory open; the icons beside it 0.9, and nothing else in its row below 0.4.
        public const double Tolerance = 0.15;
        // The button is looked for down to this size; a smaller one (a low resolution) is looked for in a doubled copy.
        // Pixel doubling blurs the match, so it's only for buttons too small otherwise.
        private const int MinFindSize = 10;
        // A match this close is certainly the button, so the search stops there.
        private const double GoodEnough = 0.03;

        /// <summary>
        /// The best match for the button in the strip, in the image's pixels (its centre and size as drawn), or null if
        /// nothing there looks like it at all. It's the button only if its score is within <see cref="Tolerance"/>.
        /// </summary>
        public static IconMatch? Best(BgraImage image, InventorySpot spot, BgraImage button)
        {
            var strip = spot.DepositStrip;
            int size = spot.DepositSize;
            if (strip.Width < size || strip.Height < size) return null;
            if (strip.Right > image.Width || strip.Bottom > image.Height) return null;
            int scale = size < MinFindSize + 2 ? 2 : 1;
            var part = Crop(image, strip, scale);
            var match = IconFinder.Find(part, button, size * scale, slotMask: false, sizeSpread: 0.1,
                goodEnough: GoodEnough, minSize: MinFindSize);
            if (match == null) return null;
            var m = match.Value;
            return new IconMatch(m.X / scale + strip.X, m.Y / scale + strip.Y, m.Size / scale, m.Score);
        }

        /// <summary>The button's centre and size, in the image's pixels, or null if it isn't found.</summary>
        public static IconMatch? Find(BgraImage image, InventorySpot spot, BgraImage button) =>
            Best(image, spot, button) is IconMatch m && m.Score <= Tolerance ? m : (IconMatch?)null;

        /// <summary>A part of an image, optionally enlarged by a whole number (each pixel repeated).</summary>
        public static BgraImage Crop(BgraImage image, System.Drawing.Rectangle part, int scale)
        {
            int width = part.Width * scale, height = part.Height * scale;
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                int from = ((part.Y + y / scale) * image.Width + part.X) * 4;
                int to = y * width * 4;
                if (scale == 1)
                {
                    Buffer.BlockCopy(image.Pixels, from, pixels, to, width * 4);
                    continue;
                }
                for (int x = 0; x < width; x++)
                    Buffer.BlockCopy(image.Pixels, from + x / scale * 4, pixels, to + x * 4, 4);
            }
            return new BgraImage(width, height, pixels);
        }
    }
}
