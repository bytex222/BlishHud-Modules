using System;
using System.Threading.Tasks;

namespace Bytex.ModuleShared
{
    /// <summary>How far the slots moved between two pictures of the inventory (<see cref="ScrollShift.Measure"/>).</summary>
    internal enum ShiftKind
    {
        /// <summary>The distance was found.</summary>
        Measured,
        /// <summary>It can't be told: several distances fit as well as each other (rows of the same item, say), or no slot is filled.</summary>
        Ambiguous,
        /// <summary>No distance fits: nothing in the first picture is still in view in the second.</summary>
        Lost,
    }

    /// <summary>
    /// Measures how far the inventory scrolled between two pictures, from its slots' columns. No Blish HUD calls, so it
    /// can be tried on saved pictures.
    /// </summary>
    internal static class ScrollShift
    {
        // A pixel agrees if its colour differs by less than this (the three channels' differences added up), as
        // InventorySpot.ColumnMoved: the world showing faintly through the window changes it less.
        private const int PixelChange = 40;
        // The share of pixels that must agree.
        private const double MinAgreement = 0.85;
        // Another distance agreeing within this of the best is as likely.
        private const double TieMargin = 0.03;
        // Distances this near the best are the same one.
        private const int SameShift = 3;

        /// <param name="grid">The slot grid in <paramref name="before"/>.</param>
        /// <param name="top">The top and <paramref name="bottom"/> of the part of the picture where slots are in view: at
        /// least the grid's whole rows, as a row can be cut off above or below them.</param>
        /// <param name="direction">1 if scrolled down (the slots moved up), -1 if up.</param>
        /// <param name="notches">How many notches the wheel was turned.</param>
        /// <param name="notchPixels">How far a notch is known to scroll, or 0: those distances are tried first (the game
        /// misses a notch now and then), which saves trying them all.</param>
        /// <param name="shift">How many pixels the slots moved, when measured.</param>
        public static ShiftKind Measure(BgraImage before, BgraImage after, SlotGridOnScreen grid, int top, int bottom, int direction, int notches, double notchPixels, out int shift)
        {
            shift = 0;
            top = Math.Max(0, top);
            bottom = Math.Min(before.Height, bottom);
            // At least half a slot must be in both pictures, or a match means little.
            int most = bottom - top - grid.Frame / 2;
            if (before.Width != after.Width || before.Height != after.Height || most < 1) return ShiftKind.Lost;

            if (!grid.Rows.Exists(r => Array.Exists(Filled(r), f => f))) return ShiftKind.Ambiguous;

            double best = MinAgreement;
            for (int n = notches; n > 0 && notchPixels > 0; n--)
            {
                int d = (int)Math.Round(n * notchPixels);
                if (d < 1 || d > most) continue;
                double agrees = Agreement(before, after, grid, top, bottom, direction, d);
                if (agrees < best) continue;
                best = agrees;
                shift = d;
            }
            if (shift > 0) return ShiftKind.Measured;

            var agreement = new double[most + 1];
            Parallel.For(1, most + 1, d => agreement[d] = Agreement(before, after, grid, top, bottom, direction, d));
            for (int d = 1; d <= most; d++)
                if (shift == 0 || agreement[d] > agreement[shift]) shift = d;
            if (agreement[shift] < MinAgreement) return ShiftKind.Lost;
            for (int d = 1; d <= most; d++)
                if (Math.Abs(d - shift) > SameShift && agreement[d] >= agreement[shift] - TieMargin) return ShiftKind.Ambiguous;
            return ShiftKind.Measured;
        }

        /// <summary>Which of a row's slots hold something.</summary>
        private static bool[] Filled(RowOnScreen row)
        {
            var filled = new bool[row.Count];
            for (int c = 0; c < filled.Length; c++) filled[c] = row.Seen[c] && !row.Empty[c];
            return filled;
        }

        /// <summary>
        /// The share of the filled slots' pixels that are the same, taking the slots to have moved by <paramref name="d"/>;
        /// 0 if not even half a filled slot would still be in view. Only those: the window behind them doesn't scroll, and empty slots
        /// look like each other.
        /// </summary>
        private static double Agreement(BgraImage before, BgraImage after, SlotGridOnScreen grid, int top, int bottom, int direction, int d)
        {
            byte[] a = before.Pixels, b = after.Pixels;
            int width = before.Width, same = 0, count = 0;
            foreach (var row in grid.Rows)
            {
                var filled = Filled(row);
                int to = row.Top - direction * d;
                int fromY = Math.Max(0, top - to), toY = Math.Min(grid.Frame, bottom - to);
                if (toY - fromY < grid.Frame / 2) continue;
                for (int c = 0; c < filled.Length && c < grid.ColumnLefts.Count; c++)
                {
                    if (!filled[c]) continue;
                    int left = grid.ColumnLefts[c], right = Math.Min(width, left + grid.Frame);
                    for (int y = fromY; y < toY; y += 2)
                        for (int x = left; x < right; x += 4)
                        {
                            int i = ((row.Top + y) * width + x) * 4, j = ((to + y) * width + x) * 4;
                            if (Math.Abs(a[i] - b[j]) + Math.Abs(a[i + 1] - b[j + 1]) + Math.Abs(a[i + 2] - b[j + 2]) < PixelChange) same++;
                            count++;
                        }
                }
            }
            return count == 0 ? 0 : (double)same / count;
        }
    }
}
