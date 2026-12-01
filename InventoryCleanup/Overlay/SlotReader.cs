using System;
using System.Collections.Generic;
using System.Linq;
using Bytex.ModuleShared;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>The inventory's slot grid as seen on screen: where each visible row and slot is.</summary>
    internal sealed class SlotGridOnScreen
    {
        /// <summary>A slot frame's size in pixels.</summary>
        public int Frame;
        /// <summary>The distance from one slot to the next, in pixels; not a whole number (73.75 at 1080p, Larger).</summary>
        public double Pitch;
        /// <summary>Each column's left edge.</summary>
        public List<int> ColumnLefts = new List<int>();
        public List<RowOnScreen> Rows = new List<RowOnScreen>();

        /// <summary>The most slots in a row: the window's column count.</summary>
        public int Columns => Rows.Count == 0 ? 0 : Rows.Max(r => r.Count);

        /// <summary>A slot's frame, in client area pixels.</summary>
        public System.Drawing.Rectangle SlotBounds(int row, int column) =>
            new System.Drawing.Rectangle(ColumnLefts[column], Rows[row].Top, Frame, Frame);
    }

    internal sealed class RowOnScreen
    {
        /// <summary>The row's frames' top edge.</summary>
        public int Top;
        /// <summary>How many slots it has, from the left: up to the last one seen.</summary>
        public int Count;
        /// <summary>There's more than a slot's spacing above it: a bag's heading (bags shown).</summary>
        public bool GapAbove;
        /// <summary>Which of its slots' frames were seen; one covered by a menu or a tooltip isn't.</summary>
        public bool[] Seen;
        /// <summary>Which of its slots look empty.</summary>
        public bool[] Empty;
    }

    /// <summary>
    /// Reads the inventory's slot grid from a picture of the game, starting from the first slot's place that
    /// <see cref="InventorySpot"/> works out from the window's emblem. Slots are found by their frames, whose four sides
    /// stand out as lines: about 1 px wide at Normal interface size, 2–3 px at Larger, so the line test looks that far
    /// either side. Rows run down the first column; a gap of more than a slot between rows is a bag's heading. Columns
    /// are found along each row, each from the one before (the spacing isn't a whole number of pixels), carrying on
    /// past slots covered by a menu or tooltip. Rows cut off by the window's edge or scrolling are left out.
    /// No Blish HUD calls, so it can be tried on saved pictures.
    /// </summary>
    internal static class SlotReader
    {
        // A square's sides must stand out as lines by this much (0–255) to be a slot frame. Measured at Larger interface
        // size, 1080p: filled slots 28–50, empty slots about 18, the game world behind about 7, a square shifted into an
        // icon up to 18 (which is why each frame is placed at the best score near where it should be, not the first).
        public const float MinEdge = 12;
        // Every side must be a line at least this clearly: a frame's weakest side scores 13 or more, while one very
        // strong edge (a bag heading's end, the window's border: 60 or more) with nothing on the other sides can lift a
        // square's average over MinEdge.
        private const float MinSide = 6;
        // An empty slot is a flat tile: its inside's brightness varies by 2–8; an icon's, by 40 or more.
        private const double EmptySpread = 14;
        private const int FrameInset = 2;
        private const int SizeSlack = 3;
        private const int MaxGap = 16;
        private const int MaxColumns = 40;
        private const int MaxRows = 40;
        // Columns not found in a row in a row before giving up on it: covered by a menu or a tooltip.
        private const int MaxMisses = 4;

        /// <param name="firstX">The first visible slot's centre (<see cref="InventorySpot.X"/>), in the picture.</param>
        /// <param name="iconSize">The icon's expected size in pixels (<see cref="InventorySpot.ExpectedIconSize"/>).</param>
        /// <returns>The grid, or null if no slot frame was found where the first slot should be.</returns>
        public static SlotGridOnScreen Read(BgraImage image, int firstX, int firstY, int iconSize)
        {
            int expected = iconSize + FrameInset * 2;
            var grey = new Grey(image, Math.Max(1, (int)Math.Round(expected / 33.0)));

            // The first slot: the square of about the frame's size with the clearest sides, at the first slot's place or
            // a little below it (the top row may be cut off by scrolling, leaving the next row's frame lower down).
            float best = 0;
            int left0 = 0, top0 = 0, frame = 0;
            int searchTop = firstY - (expected + SizeSlack) / 2 - 4;
            for (int size = expected - SizeSlack; size <= expected + SizeSlack; size++)
                for (int top = firstY - size / 2 - 4; top <= firstY + size; top++)
                    for (int left = firstX - size / 2 - 4; left <= firstX - size / 2 + 4; left++)
                    {
                        float score = grey.FrameScore(left, top, size);
                        if (score > best)
                        {
                            best = score;
                            left0 = left;
                            top0 = top;
                            frame = size;
                        }
                    }
            if (best < MinEdge) return null;

            // The spacing, roughly: where the next frame is, right of the first, or below it in a window one slot wide.
            int step = BestStep(grey, left0, top0, frame, horizontal: true);
            if (step == 0) step = BestStep(grey, left0, top0, frame, horizontal: false);
            if (step == 0) return null;

            // The search reaches a row below the first slot's place, so with the grid scrolled to the top it can take
            // the second row, when that row's frames happen to stand out more (dark icons do): a whole frame a row above,
            // still in the searched band, is the first row.
            while (top0 - step >= searchTop)
            {
                var (above, _) = grey.BestNear(left0, top0 - step, frame, 2);
                if (above == null) break;
                left0 = above.Value.x;
                top0 = above.Value.y;
            }

            // Rows, down the first column: the next row a slot below, or, past a bag's heading, further down.
            var tops = new List<(int top, bool gap)>();
            int y = top0;
            while (tops.Count < MaxRows && y + frame < image.Height - 1)
            {
                var (found, _) = grey.BestNear(left0, y, frame, 2);
                bool gap = false;
                if (found == null)
                {
                    found = FindBelow(grey, left0, y, frame, step, image.Height);
                    if (found == null) break;
                    gap = tops.Count > 0;
                }
                tops.Add((found.Value.y, gap));
                y = found.Value.y + step;
            }
            if (tops.Count == 0) return null;

            // Columns, along each row, each from the last one found, with the spacing worked out as they're found.
            var rowColumns = new List<Dictionary<int, int>>();
            double pitch = step;
            foreach (var (top, _) in tops)
            {
                var found = new Dictionary<int, int> { [0] = left0 };
                int lastK = 0, lastX = left0, misses = 0;
                for (int k = 1; k < MaxColumns && misses < MaxMisses; k++)
                {
                    int guess = (int)Math.Round(lastX + (k - lastK) * pitch);
                    if (guess + frame >= image.Width - 2) break;
                    var (spot, _) = grey.BestNear(guess, top, frame, 2, vertical: 1);
                    if (spot == null)
                    {
                        misses++;
                        continue;
                    }
                    found[k] = spot.Value.x;
                    lastK = k;
                    lastX = spot.Value.x;
                    pitch = (double)(lastX - left0) / lastK;
                    misses = 0;
                }
                rowColumns.Add(found);
            }

            var grid = new SlotGridOnScreen { Frame = frame, Pitch = pitch };
            int columns = rowColumns.Max(r => r.Keys.Max()) + 1;
            for (int k = 0; k < columns; k++)
            {
                var xs = rowColumns.Where(r => r.ContainsKey(k)).Select(r => r[k]).ToList();
                grid.ColumnLefts.Add(xs.Count > 0 ? (int)Math.Round(xs.Average()) : (int)Math.Round(left0 + k * pitch));
            }
            for (int r = 0; r < tops.Count; r++)
            {
                int count = rowColumns[r].Keys.Max() + 1;
                var row = new RowOnScreen { Top = tops[r].top, GapAbove = tops[r].gap, Count = count, Seen = new bool[count], Empty = new bool[count] };
                for (int c = 0; c < count; c++)
                {
                    row.Seen[c] = rowColumns[r].ContainsKey(c);
                    row.Empty[c] = row.Seen[c] && grey.LooksEmpty(grid.ColumnLefts[c], row.Top, frame);
                }
                grid.Rows.Add(row);
            }
            return grid;
        }

        /// <summary>The distance to the next frame right of (or below) the one at left, top; 0 if there's none.</summary>
        private static int BestStep(Grey grey, int left, int top, int frame, bool horizontal)
        {
            float best = MinEdge;
            int step = 0;
            for (int gap = 0; gap <= MaxGap; gap++)
            {
                int d = frame + gap;
                float score = horizontal ? grey.FrameScore(left + d, top, frame) : grey.FrameScore(left, top + d, frame);
                if (score > best)
                {
                    best = score;
                    step = d;
                }
            }
            return step;
        }

        /// <summary>
        /// The next row's frame below <paramref name="from"/>, past a bag's heading, within two and a half rows: the
        /// first square over the threshold, moved to the best score within half a row below it (a square partly over an
        /// icon can pass the threshold a few pixels early). A heading is about 0.6 of a row high at every interface
        /// size, so the search starts 0.4 of a row down: nearer, the heading's own edges with the top of the frames
        /// under it can pass for a frame, when the bottom of those frames is cut off by the window's edge.
        /// </summary>
        private static (int x, int y)? FindBelow(Grey grey, int left, int from, int frame, int step, int height)
        {
            for (int y = from + step * 2 / 5; y <= from + step * 5 / 2 && y + frame < height - 1; y++)
            {
                if (grey.FrameScore(left, y, frame) < MinEdge) continue;
                int bestY = y;
                float best = 0;
                for (int y2 = y; y2 < y + step / 2 && y2 + frame < height - 1; y2++)
                {
                    float score = grey.FrameScore(left, y2, frame);
                    if (score > best)
                    {
                        best = score;
                        bestY = y2;
                    }
                }
                return (left, bestY);
            }
            return null;
        }

        /// <summary>The picture's brightness, worked out once, with the tests on it.</summary>
        private sealed class Grey
        {
            private readonly float[] _grey;
            private readonly int _w, _h;
            // How far either side of a frame's edge the line test looks: the frame lines' width.
            private readonly int _d;

            public Grey(BgraImage image, int lineWidth)
            {
                _w = image.Width;
                _h = image.Height;
                _d = lineWidth;
                _grey = new float[_w * _h];
                var p = image.Pixels;
                for (int i = 0; i < _grey.Length; i++) _grey[i] = (p[i * 4] + p[i * 4 + 1] + p[i * 4 + 2]) / 3f;
            }

            /// <summary>
            /// How clearly the square's sides are lines, as a slot frame's are (as Shared/Links/IconCapture, but looking a
            /// line's width either side): for each pixel of a side, the smaller of its brightness steps to the pixels that
            /// far outside and inside, averaged along the side. An icon's own edge is a step, not a line, so it scores low.
            /// The weakest side counts double, so a square needs all four, and a square with a side under MinSide scores 0.
            /// 0 too if the square isn't wholly in the picture.
            /// </summary>
            public float FrameScore(int left, int top, int size)
            {
                int right = left + size - 1, bottom = top + size - 1, d = _d;
                if (left < d || top < d || right + d >= _w || bottom + d >= _h) return 0;
                float l = 0, r = 0, t = 0, b = 0;
                for (int i = 0; i < size; i++)
                {
                    int y = top + i, x = left + i;
                    l += Line(_grey[y * _w + left], _grey[y * _w + left - d], _grey[y * _w + left + d]);
                    r += Line(_grey[y * _w + right], _grey[y * _w + right + d], _grey[y * _w + right - d]);
                    t += Line(_grey[top * _w + x], _grey[(top - d) * _w + x], _grey[(top + d) * _w + x]);
                    b += Line(_grey[bottom * _w + x], _grey[(bottom + d) * _w + x], _grey[(bottom - d) * _w + x]);
                }
                l /= size; r /= size; t /= size; b /= size;
                float weakest = Math.Min(Math.Min(l, r), Math.Min(t, b));
                if (weakest < MinSide) return 0;
                return (l + r + t + b + weakest * 2) / 6;
            }

            private static float Line(float pixel, float outside, float inside) =>
                Math.Min(Math.Abs(pixel - outside), Math.Abs(pixel - inside));

            /// <summary>The frame with the best score within <paramref name="slack"/> px of x, y (and <paramref name="vertical"/> px up or down), if one passes.</summary>
            public ((int x, int y)? spot, float score) BestNear(int x, int y, int frame, int slack, int vertical = -1)
            {
                if (vertical < 0) vertical = slack;
                float best = MinEdge;
                (int, int)? found = null;
                for (int yy = y - vertical; yy <= y + vertical; yy++)
                    for (int xx = x - slack; xx <= x + slack; xx++)
                    {
                        float score = FrameScore(xx, yy, frame);
                        if (score > best)
                        {
                            best = score;
                            found = (xx, yy);
                        }
                    }
                return (found, best);
            }

            /// <summary>An empty slot is a flat tile inside its frame; an icon varies a lot.</summary>
            public bool LooksEmpty(int left, int top, int frame)
            {
                int inset = Math.Max(4, frame / 8);
                double sum = 0, squares = 0;
                int n = 0;
                for (int y = top + inset; y < top + frame - inset; y += 2)
                    for (int x = left + inset; x < left + frame - inset; x += 2)
                    {
                        if (x < 0 || y < 0 || x >= _w || y >= _h) continue;
                        float v = _grey[y * _w + x];
                        sum += v;
                        squares += v * v;
                        n++;
                    }
                if (n == 0) return false;
                double mean = sum / n;
                return Math.Sqrt(Math.Max(0, squares / n - mean * mean)) < EmptySpread;
            }
        }
    }
}
