using System;
using System.Collections.Generic;
using System.Drawing;
using Bytex.ModuleShared;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>The rows of a list on screen (the vendor's Sell tab) and their icons, in client area pixels.</summary>
    internal sealed class ListOnScreen
    {
        /// <summary>The rows' left edge, as found (within a few pixels of where it was expected).</summary>
        public int Left;
        public int RowHeight;
        /// <summary>The rows' right edge, where the watcher knows it (the close button's column); 0 if not known.</summary>
        public int Right;
        /// <summary>Each whole row's icon; rows cut off by the list's top or bottom edge aren't in it.</summary>
        public List<Rectangle> Icons = new List<Rectangle>();
    }

    /// <summary>
    /// Reads a list's rows: each is a band darker than the window behind it (or, hovered or chosen, much lighter), from
    /// the list's left edge, as tall as a row, with the item's icon at its left. Bag names between them are text on the window itself, starting left of the
    /// rows' edge. No Blish HUD dependency, so it can be tried on saved pictures.
    /// </summary>
    internal static class ListReader
    {
        // A row's edge: the three columns inside it are flat and darker than the three outside by this share and a few
        // levels (at 1080p over a dark wall: 6–12 inside, 14–25 outside; the window is see-through, so both follow
        // what's behind it). Text crossing the edge (a bag's name) makes the columns uneven, so its lines aren't a row.
        private const double DarkerShare = 1.25;
        private const int DarkerBy = 2, InsideSpread = 6, OutsideSpread = 8;
        // A hovered or chosen row is lit instead: 89–103 inside against 14–25 outside at 1080p over a dark wall.
        private const double LighterShare = 1.5;
        private const int LighterBy = 20;
        // The edge is looked for this far either side of where it's expected (rounding at other interface sizes).
        private const int LeftSlack = 3;

        /// <param name="left">Where the rows' left edge is expected.</param>
        /// <param name="top">The topmost and bottommost lines a row may be on.</param>
        public static ListOnScreen Read(BgraImage image, int left, int top, int bottom, int rowHeight, int iconSize, int inset)
        {
            var result = new ListOnScreen { Left = left, RowHeight = rowHeight };
            top = Math.Max(0, top);
            bottom = Math.Min(image.Height - 1, bottom);
            if (rowHeight < 8 || bottom - top < rowHeight || left - LeftSlack - 3 < 0 || left + LeftSlack + iconSize + inset >= image.Width)
                return result;

            // The edge that the most lines agree on, dark rows' and lit ones' (with every row hovered or chosen, there
            // are no dark lines; looking for those alone, the edge went astray and no row was read).
            Edge[] best = null;
            int bestCount = -1;
            for (int x = left - LeftSlack; x <= left + LeftSlack; x++)
            {
                var lines = new Edge[bottom - top + 1];
                int count = 0;
                for (int y = top; y <= bottom; y++)
                    if ((lines[y - top] = EdgeAt(image, x, y)) != Edge.None) count++;
                if (count > bestCount)
                {
                    bestCount = count;
                    best = lines;
                    result.Left = x;
                }
            }

            // Runs of edge lines of one kind as tall as a row (a line or two either way, as rows are drawn at fractional
            // places): a lit row next to a dark one is two rows.
            int slack = Math.Max(2, rowHeight / 12);
            for (int y = 0; y < best.Length;)
            {
                var kind = best[y];
                if (kind == Edge.None)
                {
                    y++;
                    continue;
                }
                int start = y;
                while (y < best.Length && best[y] == kind) y++;
                int length = y - start;
                // A run the list's top or bottom edge cuts off isn't a whole row.
                if (Math.Abs(length - rowHeight) > slack || start == 0 || y == best.Length) continue;
                // Centred in the run, so a line more or less at either end doesn't move it.
                int rowTop = top + start + (length - rowHeight) / 2;
                result.Icons.Add(new Rectangle(result.Left + inset, rowTop + inset, iconSize, iconSize));
            }
            return result;
        }

        private enum Edge : byte { None, Dark, Lit }

        /// <summary>
        /// Whether the line at <paramref name="y"/> is a row's: flat from x and flat just left of it, darker inside (a row)
        /// or much lighter (a hovered or chosen row).
        /// </summary>
        private static Edge EdgeAt(BgraImage image, int x, int y)
        {
            int insideMin = int.MaxValue, insideMax = int.MinValue, outsideMin = int.MaxValue, outsideMax = int.MinValue, inside = 0, outside = 0;
            var p = image.Pixels;
            int row = y * image.Width;
            for (int d = 0; d < 3; d++)
            {
                int i = (row + x + d) * 4, o = (row + x - 3 + d) * 4;
                int a = p[i] + p[i + 1] + p[i + 2], b = p[o] + p[o + 1] + p[o + 2];
                inside += a;
                outside += b;
                insideMin = Math.Min(insideMin, a);
                insideMax = Math.Max(insideMax, a);
                outsideMin = Math.Min(outsideMin, b);
                outsideMax = Math.Max(outsideMax, b);
            }
            // Sums of three channels over three pixels: nine times the mean brightness.
            if (insideMax - insideMin > InsideSpread * 3 || outsideMax - outsideMin > OutsideSpread * 3) return Edge.None;
            if (inside * DarkerShare + DarkerBy * 9 < outside) return Edge.Dark;
            if (outside * LighterShare + LighterBy * 9 < inside) return Edge.Lit;
            return Edge.None;
        }

        /// <summary>The brightness of every few pixels down the rows' icon column, to tell whether the list changed.</summary>
        public static byte[] PrintOf(BgraImage image, int left, int width, int top, int bottom, int step)
        {
            top = Math.Max(0, top);
            bottom = Math.Min(image.Height, bottom);
            left = Math.Max(0, left);
            width = Math.Min(image.Width - left, width);
            if (width <= 0 || bottom <= top) return null;
            int columns = (width + step - 1) / step, rows = (bottom - top + step - 1) / step;
            var print = new byte[columns * rows];
            var p = image.Pixels;
            for (int y = 0; y < rows; y++)
            {
                int i = ((top + y * step) * image.Width + left) * 4;
                for (int x = 0; x < columns; x++, i += step * 4)
                    print[y * columns + x] = (byte)((p[i] + p[i + 1] + p[i + 2]) / 3);
            }
            return print;
        }
    }
}
