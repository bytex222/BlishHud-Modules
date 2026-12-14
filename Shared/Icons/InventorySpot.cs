using System;
using Blish_HUD;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// Where the inventory window is, from its emblem, in pixels from the top left of the game's client area. Only
    /// valid for a client area of the same size, since the game lays out its windows for that size.
    /// </summary>
    internal sealed class InventorySpot
    {
        // Inventory icon size in screen pixels at each interface size, before the game's DPI scaling.
        private static readonly int[] IconSizes = { 45, 50, 56, 62 }; // Small, Normal, Large, Larger

        // The emblem picture (the whole bag, 80 px at 25, 23 of the game's own 128 px texture, asset 156022) is drawn
        // at this share of a slot's size.
        private const double EmblemPerSlot = 100 / 67.0;
        // The first slot's centre from the emblem's centre, in slots. The window's top left is fixed to the emblem,
        // and the first column, a row below the search box, is in its scrolling grid at any window size.
        private const double FirstSlotRight = 1.2, FirstSlotDown = 2.91;

        // A pixel has changed if its colour moved this much (the three channels' differences added up), more than the
        // game world showing faintly through the inventory's background does.
        private const int PixelChange = 40;
        // The inventory moved if this share of the pixels around the spot changed. Scrolling changes most of them;
        // an animated slot (the glow on new items) only a few.
        private const double MovedShare = 0.04;

        // The top of the scrolling grid, just inside its edge, from the emblem's centre, in slots (measured at 1080p,
        // Normal and Larger): a row whose frame starts above it is cut off.
        private const double GridTopDown = 1.76;

        /// <summary>The emblem's centre and size as drawn.</summary>
        public int EmblemX, EmblemY, EmblemSize;
        public int ClientWidth, ClientHeight;

        /// <summary>An inventory slot's size, in pixels.</summary>
        public int Slot => (int)Math.Round(EmblemSize / EmblemPerSlot);
        /// <summary>The first slot's centre: where the wheel scrolls the inventory.</summary>
        public int X => EmblemX + (int)Math.Round(Slot * FirstSlotRight);
        public int Y => EmblemY + (int)Math.Round(Slot * FirstSlotDown);

        /// <summary>The top of the part of the window that scrolls.</summary>
        public int GridTop => EmblemY + (int)Math.Round(Slot * GridTopDown);

        /// <summary>The emblem's size for slots of about this size.</summary>
        public static int EmblemSizeFor(int slot) => (int)Math.Round(slot * EmblemPerSlot);

        /// <summary>The emblem's size for the interface size and DPI scaling now.</summary>
        public static int ExpectedEmblemSize() => EmblemSizeFor(ExpectedIconSize());

        /// <summary>
        /// Whether the emblem is still drawn here in <paramref name="image"/> (a picture of a client area of the same
        /// size), scoring <paramref name="tolerance"/> or better.
        /// </summary>
        public bool StillAt(BgraImage image, BgraImage emblem, double tolerance) =>
            ClientWidth == image.Width && ClientHeight == image.Height
            && IconFinder.ScoreAt(image, emblem, EmblemX, EmblemY, EmblemSize, slotMask: false) <= tolerance;

        /// <summary>
        /// The best match for the emblem anywhere in the picture, at about <see cref="ExpectedEmblemSize"/>, whatever
        /// its score (the caller decides what's good enough); null if nothing looks like it at all.
        /// </summary>
        public static IconMatch? Search(BgraImage image, BgraImage emblem, double sizeSpread, double goodEnough) =>
            IconFinder.Find(image, emblem, ExpectedEmblemSize(), slotMask: false, sizeSpread: sizeSpread, goodEnough: goodEnough);

        /// <summary>The spot for an emblem found in a picture of the whole client area.</summary>
        public static InventorySpot At(IconMatch match, BgraImage image) => new InventorySpot
        {
            EmblemX = match.X, EmblemY = match.Y, EmblemSize = match.Size,
            ClientWidth = image.Width, ClientHeight = image.Height,
        };

        /// <summary>
        /// The size an item's icon is drawn at in the inventory, in screen pixels, for the interface size and the game's
        /// DPI scaling.
        /// </summary>
        public static int ExpectedIconSize()
        {
            int index = Math.Max(0, Math.Min(IconSizes.Length - 1, (int)GameService.Gw2Mumble.UI.UISize));
            return (int)Math.Round(IconSizes[index] * Gw2Window.GameDpiScale());
        }

        // The Deposit All Materials button (the picture is the game's own, asset 2338897, transparent around its
        // hexagon) is this share of a slot (24.6 px at 1080p and Normal interface size), and its centre is this many
        // slots below the emblem's, in the row of icons at the window's top right. How far right depends on the
        // window's width.
        private const double DepositPerSlot = 0.459;
        private const double DepositDown = 0.93;

        /// <summary>The Deposit All Materials button's size as drawn.</summary>
        public int DepositSize => (int)Math.Round(Slot * DepositPerSlot);

        /// <summary>The strip of the screen to look for the Deposit All Materials button in: right of the emblem, around its row.</summary>
        public System.Drawing.Rectangle DepositStrip
        {
            get
            {
                int centre = EmblemY + (int)Math.Round(Slot * DepositDown);
                int left = Math.Max(0, EmblemX + Slot);
                int top = Math.Max(0, centre - Slot / 2);
                int bottom = Math.Min(ClientHeight, centre + Slot / 2);
                return new System.Drawing.Rectangle(left, top, Math.Max(0, ClientWidth - left), Math.Max(0, bottom - top));
            }
        }

        /// <summary>
        /// Whether the inventory around the spot looks different between two screenshots. Only the spot's own column,
        /// three slots up and down, is compared: that's inside the inventory's grid wherever the spot is, while slots to
        /// the side could be past the window's edge, where the game world moves.
        /// </summary>
        public bool ColumnMoved(BgraImage a, BgraImage b)
        {
            if (a.Width != b.Width || a.Height != b.Height) return true;
            int slot = Slot;
            int left = Math.Max(0, X - slot * 2 / 5), right = Math.Min(a.Width, X + slot * 2 / 5);
            int top = Math.Max(0, Y - slot * 3), bottom = Math.Min(a.Height, Y + slot * 3);
            int changed = 0, count = 0;
            for (int y = top; y < bottom; y += 2)
            {
                // Not the slot the wheel is turned over: its hover highlight fades in and out with the cursor.
                if (Math.Abs(y - Y) < slot * 3 / 5) continue;
                for (int x = left; x < right; x += 2)
                {
                    int i = (y * a.Width + x) * 4;
                    int difference = Math.Abs(a.Pixels[i] - b.Pixels[i]) + Math.Abs(a.Pixels[i + 1] - b.Pixels[i + 1]) + Math.Abs(a.Pixels[i + 2] - b.Pixels[i + 2]);
                    if (difference > PixelChange) changed++;
                    count++;
                }
            }
            return count == 0 || (double)changed / count >= MovedShare;
        }
    }
}
