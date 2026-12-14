using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// Looks for an item's icon slot by slot in a grid <see cref="SlotReader"/> read, so no slot is passed over as
    /// <see cref="IconFinder.Find"/>'s coarse search may do. No Blish HUD calls, so it can be tried on saved pictures.
    /// </summary>
    internal static class SlotSearch
    {
        // Icons are drawn a pixel or so off the expected size, and a slot's centre is up to a pixel off as the slots'
        // spacing is fractional: both are tried around the guess.
        private const int SizeSpread = 2;
        // At the guessed place and size the right icon scores 0.03–0.15 and others 0.59 or more: over this, it's not it.
        private const double QuickReject = 0.4;

        /// <summary>
        /// The slot that looks most like the icon, whatever its score (the caller decides what's good enough), or null
        /// if the grid has no slots. Every column of every row is scored, also where the slot looks covered or empty or
        /// the row seems to end sooner (a hovered last slot's frame isn't read): one read wrong isn't missed, and where
        /// there's no icon it scores badly.
        /// </summary>
        /// <param name="iconSize">The icon's expected size in pixels.</param>
        public static IconMatch? Best(BgraImage image, SlotGridOnScreen grid, BgraImage icon, int iconSize)
        {
            var slots = new List<System.Drawing.Rectangle>();
            for (int r = 0; r < grid.Rows.Count; r++)
                for (int c = 0; c < grid.ColumnLefts.Count; c++)
                    slots.Add(grid.SlotBounds(r, c));
            var matches = new IconMatch[slots.Count];
            Parallel.For(0, slots.Count, i =>
                matches[i] = Score(image, icon, slots[i].X + slots[i].Width / 2, slots[i].Y + slots[i].Height / 2, iconSize));

            IconMatch? best = null;
            foreach (var match in matches)
                if (best == null || match.Score < best.Value.Score) best = match;
            return best;
        }

        /// <summary>The icon's best score a pixel around (cx, cy) and a couple of pixels around its size.</summary>
        private static IconMatch Score(BgraImage image, BgraImage icon, int cx, int cy, int iconSize)
        {
            var best = new IconMatch(cx, cy, iconSize, IconFinder.ScoreAt(image, icon, cx, cy, iconSize));
            if (best.Score > QuickReject) return best;
            for (int size = iconSize - SizeSpread; size <= iconSize + SizeSpread; size++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        double score = IconFinder.ScoreAt(image, icon, cx + dx, cy + dy, size);
                        if (score < best.Score) best = new IconMatch(cx + dx, cy + dy, size, score);
                    }
            return best;
        }
    }
}
