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
        // A frame found along a row or down a column must be a line (a difference over CoverLine in some colour
        // channel to both sides) along at least MinCover of each side (Grey.Whole). Measured at Normal interface size,
        // 1080p, on three pictures with the window over busy, colourful ground: frames 0.89 or more on their weakest
        // side, masterwork green ones and empty slots included; the world past the window's edge 0.69 at most.
        private const float CoverLine = 12;
        private const float MinCover = 0.8f;
        // An empty slot is a flat tile: its inside's brightness varies by 2–8; an icon's, by 40 or more.
        private const double EmptySpread = 14;
        private const int FrameInset = 2;
        private const int SizeSlack = 3;
        private const int MaxGap = 16;
        private const int MaxColumns = 40;
        private const int MaxRows = 40;
        // Columns not found in a row in a row before giving up on it: covered by a menu or a tooltip.
        private const int MaxMisses = 4;
        // The share of a frame's top and left sides from its top left corner that a corner mark may cover (Grey.Whole).
        private const double CornerMarkShare = 0.4;

        // A row's frame is looked for in this many columns after the first, when the first's line test fails: an icon
        // reaching its frame (a bright edge just inside) spoils it, and the row was then taken for a bag's heading.
        private const int RowColumnsTried = 3;
        // The shared inventory slots are a few pixels further from the first bag row than the spacing (64 px against 59
        // at 1080p Normal): a row is looked for from this far below where it should be, down to a quarter of a row,
        // before it's taken to be past a heading (which needs 0.4 of a row more).
        private const int SmallGapFrom = 3, SmallGapPer = 4;

        // How far from a known grid's places a slot's frame may be found by Check: as far as Read places frames.
        private const int CheckSlack = 2;

        /// <summary>
        /// A picture made ready for reading, for <see cref="Read(Picture, int, int, SlotGridOnScreen)"/>
        /// and <see cref="Check"/> on the same look. Its buffer is reused by the next picture made, so only the latest
        /// one can be read.
        /// </summary>
        public sealed class Picture
        {
            internal readonly BgraImage Image;
            internal readonly int IconSize;
            internal readonly Grey Grey;

            /// <param name="iconSize">The icon's expected size in pixels (<see cref="InventorySpot.ExpectedIconSize"/>).</param>
            /// <param name="regionLeft">Left of this (and above <paramref name="regionTop"/>) nothing is read: the inventory's
            /// grid is right of and below its emblem.</param>
            /// <param name="cornerMarks">The slots may have a mark over their frame's top left corner (the Hero window's
            /// chain on bound items): only the rest of the top and left sides must be whole lines.</param>
            public Picture(BgraImage image, int iconSize, int regionLeft = 0, int regionTop = 0, bool cornerMarks = false)
            {
                Image = image;
                IconSize = iconSize;
                Grey = new Grey(image, LineWidth(iconSize), regionLeft, regionTop, cornerMarks: cornerMarks);
            }
        }

        // A slot frame's lines are about this many times thinner than the frame (2 px at 1080p Larger, 66 px frames).
        private const double FramePerLine = 33.0;

        /// <summary>The width of a slot frame's lines, for icons of this size: how far either side the line test looks.</summary>
        private static int LineWidth(int iconSize) => Math.Max(1, (int)Math.Round((iconSize + FrameInset * 2) / FramePerLine));

        /// <param name="firstX">The first visible slot's centre (<see cref="InventorySpot.X"/>), in the picture.</param>
        /// <param name="iconSize">The icon's expected size in pixels (<see cref="InventorySpot.ExpectedIconSize"/>).</param>
        /// <param name="previous">The last look's grid, if the window hasn't moved since: its first slot is tried first,
        /// which saves the search for it when the inventory hasn't scrolled.</param>
        /// <param name="regionLeft">Left of this (and above <paramref name="regionTop"/>) nothing is read: the inventory's
        /// grid is right of and below its emblem.</param>
        /// <returns>The grid, or null if no slot frame was found where the first slot should be.</returns>
        /// <remarks>Not used by the watcher, which makes a <see cref="Picture"/> once a look: kept for trying the reading
        /// on saved screenshots outside the game.</remarks>
        public static SlotGridOnScreen Read(BgraImage image, int firstX, int firstY, int iconSize,
            SlotGridOnScreen previous = null, int regionLeft = 0, int regionTop = 0) =>
            Read(new Picture(image, iconSize, regionLeft, regionTop), firstX, firstY, previous);

        /// <summary>
        /// Which of a known grid's slots are still at their places in this picture: each is seen if a whole frame is
        /// within a couple of pixels of it, and its emptiness is read there. The grid's places, rows and columns are kept
        /// as they were, so a slot covered by a tooltip or a menu is only unseen, where <see cref="Read(Picture, int, int, SlotGridOnScreen)"/>
        /// would lose its row or column, or start the grid elsewhere.
        /// </summary>
        /// <param name="seen">How many of the grid's slots were seen.</param>
        public static SlotGridOnScreen Check(Picture picture, SlotGridOnScreen grid, out int seen)
        {
            var grey = picture.Grey;
            var result = new SlotGridOnScreen { Frame = grid.Frame, Pitch = grid.Pitch, ColumnLefts = grid.ColumnLefts };
            seen = 0;
            foreach (var old in grid.Rows)
            {
                var row = new RowOnScreen { Top = old.Top, Count = old.Count, GapAbove = old.GapAbove, Seen = new bool[old.Count], Empty = new bool[old.Count] };
                for (int c = 0; c < old.Count && c < grid.ColumnLefts.Count; c++)
                {
                    var (spot, _) = grey.BestNear(grid.ColumnLefts[c], old.Top, grid.Frame, CheckSlack);
                    if (spot == null) continue;
                    row.Seen[c] = true;
                    row.Empty[c] = grey.LooksEmpty(spot.Value.x, spot.Value.y, grid.Frame);
                    seen++;
                }
                result.Rows.Add(row);
            }
            return result;
        }

        /// <summary>
        /// Whether there's a slot frame below the grid's last row in its first column, a row down or past a bag's
        /// heading, found as <see cref="Read(Picture, int, int, SlotGridOnScreen)"/> finds rows: the window made taller
        /// shows more rows without changing any of the grid's own pixels.
        /// </summary>
        /// <remarks>Only the strip it searches is read, so a look that finds nothing else changed stays cheap.</remarks>
        public static bool MoreBelow(BgraImage image, int iconSize, SlotGridOnScreen grid)
        {
            if (grid.Rows.Count == 0 || grid.ColumnLefts.Count == 0) return false;
            int height = image.Height;
            int step = (int)Math.Round(grid.Pitch);
            int left = grid.ColumnLefts[0], y = grid.Rows[grid.Rows.Count - 1].Top + step;
            if (y + grid.Frame >= height - 1) return false;
            // The first column, a frame's width and the search's slack either side, from just above the next row down
            // past where FindBelow looks (two and a half rows, and a frame).
            int margin = LineWidth(iconSize) + CheckSlack + 1;
            var grey = new Grey(image, LineWidth(iconSize), left - margin, y - margin,
                left + grid.Frame + margin, y + step * 3 + grid.Frame + margin);
            if (grey.BestNear(left, y, grid.Frame, CheckSlack).spot != null) return true;
            return FindBelow(grey, left, y, grid.Frame, step, height) != null;
        }

        /// <inheritdoc cref="Read(BgraImage, int, int, int, SlotGridOnScreen, int, int)"/>
        /// <param name="xSlack">How far either side of <paramref name="firstX"/> the first slot's frame is looked for.</param>
        /// <param name="maxRight">No frame is read past this x (the next pane of a window with two), or -1 for the picture's edge.</param>
        /// <param name="knownStep">The distance from one slot to the next, in whole pixels, where the window's grid is
        /// known to have it (the Hero window's), so a grid of one slot, or a first row found with one slot, still reads;
        /// 0 to work it out from the frames.</param>
        public static SlotGridOnScreen Read(Picture picture, int firstX, int firstY, SlotGridOnScreen previous = null,
            int xSlack = 4, int maxRight = -1, int knownStep = 0)
        {
            var image = picture.Image;
            int rightEdge = maxRight < 0 ? image.Width - 2 : Math.Min(image.Width - 2, maxRight);
            int expected = picture.IconSize + FrameInset * 2;
            var grey = picture.Grey;
            // The first whole row can be up to a frame above the first slot's place: scrolled so a row is cut off at the
            // top of the grid, the next one starts anywhere from the grid's top edge down (at Normal interface size the
            // emblem puts the first slot's place about half a row below that edge).
            int searchTop = firstY - (expected + SizeSlack) / 2 - 4 - (expected + SizeSlack);

            int left0 = 0, top0 = 0, frame = 0;
            bool seeded = false;
            if (previous != null && previous.Rows.Count > 0 && Math.Abs(previous.Frame - expected) <= SizeSlack)
            {
                var (spot, _) = grey.BestNear(previous.ColumnLefts[0], previous.Rows[0].Top, previous.Frame, 2);
                if (spot != null)
                {
                    (left0, top0) = spot.Value;
                    frame = previous.Frame;
                    seeded = true;
                }
            }

            if (!seeded)
            {
                // The first slot: the square of about the frame's size with the clearest sides, from a frame above the
                // first slot's place to a frame below it (the top row may be cut off by scrolling, leaving the next row's
                // frame higher or lower down).
                // Only whole frames: a square from inside the first row down to the bag heading's edge below it can
                // outscore the row's own frames (28.4 to 28.2 at 1080p Larger), and the rows, which need whole frames,
                // then started at the next bag.
                float best = 0;
                for (int size = expected - SizeSlack; size <= expected + SizeSlack; size++)
                    for (int top = firstY - size / 2 - 4 - size; top <= firstY + size; top++)
                        for (int left = firstX - size / 2 - xSlack; left <= firstX - size / 2 + xSlack && left + size < rightEdge; left++)
                        {
                            float score = grey.FrameScore(left, top, size);
                            if (score > best && grey.Whole(left, top, size))
                            {
                                best = score;
                                left0 = left;
                                top0 = top;
                                frame = size;
                            }
                        }
                if (best < MinEdge) return null;
            }

            // The spacing, roughly: where the next frame is, right of the first, or below it in a window one slot wide.
            int step = knownStep > 0 ? knownStep : BestStep(grey, left0, top0, frame, horizontal: true);
            if (step == 0) step = BestStep(grey, left0, top0, frame, horizontal: false);
            // A row of one slot with a bag's heading under it (a 20-slot bag's last row, 19 columns wide): the search can
            // take it over the full row above (36.9 to 36.6 at 1080p Normal), and only that row has the next frame. The
            // search for rows above then starts the grid there.
            if (step == 0) step = BestStep(grey, left0, top0, frame, horizontal: false, back: true);
            // Scrolled so that row is the top one shown: the spacing along the next row, past the heading.
            if (step == 0 && FindBelow(grey, left0, top0, frame, frame * 11 / 10, image.Height) is (int, int) next)
                step = BestStep(grey, next.x, next.y, frame, horizontal: true);
            if (step == 0) return null;

            // The search reaches a row below the first slot's place, so with the grid scrolled to the top it can take
            // the second row, when that row's frames happen to stand out more (dark icons do): a whole frame a row above,
            // still in the searched band, is the first row.
            // The shared inventory slots' row is a few pixels further up than the spacing: it's looked for that far too,
            // so the grid starts at it whichever of the two rows the search took.
            while (top0 - step >= searchTop)
            {
                var (above, _) = grey.BestNear(left0, top0 - step, frame, 2);
                if (above != null)
                {
                    left0 = above.Value.x;
                    top0 = above.Value.y;
                    continue;
                }
                int from = Math.Max(searchTop, top0 - step - step / SmallGapPer), to = top0 - step - SmallGapFrom;
                if (from > to) break;
                var (higher, _) = BestIn(grey, left0, from, to, frame);
                if (higher == null) break;
                left0 = higher.Value.x;
                top0 = higher.Value.y;
            }

            // Rows, down the first column: the next row a slot below (a few pixels further below the shared inventory
            // slots), or, past a bag's heading, further down.
            var tops = new List<(int top, bool gap)>();
            int y = top0;
            while (tops.Count < MaxRows && y + frame < image.Height - 1)
            {
                var found = NextRow(grey, left0, y, frame, step, rightEdge);
                bool gap = false;
                if (found == null)
                {
                    found = FindNear(grey, left0, y + SmallGapFrom, y + step / SmallGapPer, frame, step, rightEdge);
                    if (found == null) found = FindBelow(grey, left0, y, frame, step, image.Height)?.y;
                    if (found == null) break;
                    gap = tops.Count > 0;
                }
                tops.Add((found.Value, gap));
                y = found.Value + step;
            }
            if (tops.Count == 0) return null;

            // Columns, along each row, each from the last one found, with the spacing worked out as they're found.
            var rowColumns = new List<Dictionary<int, int>>();
            double pitch = step;
            // The most columns any row has without a gap. A row carries on past a gap (a slot covered by a menu or a
            // tooltip), but only as far as this: past the window's edge (a bag's last row ends short of it), the world
            // can pass for frames (cobblestones do), and with the camera moving the count would change from look to
            // look, which counts as the grid moving and hides the markers.
            int widest = 1;
            foreach (var (top, _) in tops)
            {
                var found = new Dictionary<int, int> { [0] = left0 };
                int lastK = 0, lastX = left0, misses = 0;
                bool gapless = true;
                for (int k = 1; k < MaxColumns && misses < MaxMisses; k++)
                {
                    int guess = (int)Math.Round(lastX + (k - lastK) * pitch);
                    if (guess + frame >= rightEdge) break;
                    var (spot, _) = grey.BestNear(guess, top, frame, 2, vertical: 1);
                    if (spot == null)
                    {
                        misses++;
                        gapless = false;
                        continue;
                    }
                    if (gapless) widest = Math.Max(widest, k + 1);
                    found[k] = spot.Value.x;
                    lastK = k;
                    lastX = spot.Value.x;
                    pitch = (double)(lastX - left0) / lastK;
                    misses = 0;
                }
                rowColumns.Add(found);
            }
            foreach (var found in rowColumns)
                foreach (int k in found.Keys.Where(k => k >= widest).ToList()) found.Remove(k);
            // The spacing from the columns kept, the furthest apart (the last row's may have run on to one left out).
            int far = rowColumns.Max(r => r.Keys.Max());
            if (far > 0) pitch = rowColumns.Where(r => r.ContainsKey(far)).Average(r => (double)(r[far] - left0) / far);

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

        /// <summary>
        /// The top of the row whose frames should be at <paramref name="top"/>: the first column's frame, or, when an
        /// icon that reaches its frame spoils that one's line test (a bright edge just inside it), one of the next few
        /// columns' frames. A bag's heading has no frames in any column there. Null if none is found.
        /// </summary>
        private static int? NextRow(Grey grey, int left0, int top, int frame, int step, int rightEdge)
        {
            for (int k = 0; k <= RowColumnsTried; k++)
            {
                int x = left0 + k * step;
                if (x + frame >= rightEdge) break;
                var (spot, _) = grey.BestNear(x, top, frame, 2);
                if (spot != null) return spot.Value.y;
            }
            return null;
        }

        /// <summary>
        /// The best whole frame with its top from <paramref name="from"/> to <paramref name="to"/>, in the first few
        /// columns: the first bag row under the shared inventory slots is a few pixels further down than the spacing.
        /// </summary>
        private static int? FindNear(Grey grey, int left0, int from, int to, int frame, int step, int rightEdge)
        {
            for (int k = 0; k <= RowColumnsTried; k++)
            {
                int x = left0 + k * step;
                if (x + frame >= rightEdge) break;
                var (spot, _) = BestIn(grey, x, from, to, frame);
                if (spot != null) return spot.Value.y;
            }
            return null;
        }

        /// <summary>The best whole frame within 2 px of <paramref name="x"/>, its top from <paramref name="from"/> to <paramref name="to"/>.</summary>
        private static ((int x, int y)? spot, float score) BestIn(Grey grey, int x, int from, int to, int frame)
        {
            float best = MinEdge;
            (int, int)? found = null;
            for (int y = from; y <= to; y++)
                for (int xx = x - 2; xx <= x + 2; xx++)
                {
                    float score = grey.FrameScore(xx, y, frame);
                    if (score > best && grey.Whole(xx, y, frame))
                    {
                        best = score;
                        found = (xx, y);
                    }
                }
            return (found, best);
        }

        /// <summary>
        /// The distance to the next whole frame right of (or below) the one at left, top; 0 if there's none. Whole: next
        /// to an empty slot, whose frame scores low, a square from inside it across to the next slot's frame scored more
        /// (69 px against 59 at 1080p Normal).
        /// </summary>
        /// <param name="back">Look left of (or above) it instead.</param>
        private static int BestStep(Grey grey, int left, int top, int frame, bool horizontal, bool back = false)
        {
            float best = MinEdge;
            int step = 0;
            for (int gap = 0; gap <= MaxGap; gap++)
            {
                int d = back ? -(frame + gap) : frame + gap;
                int x = horizontal ? left + d : left, y = horizontal ? top : top + d;
                float score = grey.FrameScore(x, y, frame);
                if (score > best && grey.Whole(x, y, frame))
                {
                    best = score;
                    step = Math.Abs(d);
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
                int bestY = -1;
                float best = 0;
                for (int y2 = y; y2 < y + step / 2 && y2 + frame < height - 1; y2++)
                {
                    float score = grey.FrameScore(left, y2, frame);
                    if (score > best && grey.Whole(left, y2, frame))
                    {
                        best = score;
                        bestY = y2;
                    }
                }
                if (bestY >= 0) return (left, bestY);
                y += step / 2 - 1; // nothing whole there: the world below the window, say
            }
            return null;
        }

        /// <summary>
        /// The tests on a picture's pixels right of and below a corner (and, for a strip, left of and above another; the
        /// rest isn't read). Coordinates are the picture's. Lines are measured by colour, not only brightness: a pixel
        /// differs from another by the most any colour channel does. A rarity frame's green against the slots' brown
        /// background is about as bright (90 to 87 as an average of the channels), so by brightness alone the frames of
        /// masterwork items, and the bottom of some icons' frames over an orange glow, weren't seen; a grey frame scores
        /// the same either way.
        /// </summary>
        internal sealed class Grey
        {
            private readonly byte[] _p;
            private readonly int _stride;
            // The part read: from (_x0, _y0) to (_right, _bottom), exclusive.
            private readonly int _x0, _y0, _right, _bottom;
            // How far either side of a frame's edge the line test looks: the frame lines' width.
            private readonly int _d;
            // A mark may cover each frame's top left corner: Whole skips that much of the top and left sides.
            private readonly bool _cornerMarks;

            /// <param name="right">Right of this (and below <paramref name="bottom"/>) nothing is read either; -1: the picture's edges.</param>
            /// <param name="cornerMarks">See <see cref="Picture"/>.</param>
            public Grey(BgraImage image, int lineWidth, int left = 0, int top = 0, int right = -1, int bottom = -1, bool cornerMarks = false)
            {
                _p = image.Pixels;
                _stride = image.Width * 4;
                _cornerMarks = cornerMarks;
                _x0 = Math.Max(0, Math.Min(left, image.Width - 1));
                _y0 = Math.Max(0, Math.Min(top, image.Height - 1));
                _right = right < 0 ? image.Width : Math.Max(_x0 + 1, Math.Min(right, image.Width));
                _bottom = bottom < 0 ? image.Height : Math.Max(_y0 + 1, Math.Min(bottom, image.Height));
                _d = lineWidth;
            }

            private int Index(int x, int y) => y * _stride + x * 4;

            /// <summary>How much two pixels differ: the most any colour channel does.</summary>
            private float Diff(int a, int b)
            {
                var p = _p;
                int db = Math.Abs(p[a] - p[b]), dg = Math.Abs(p[a + 1] - p[b + 1]), dr = Math.Abs(p[a + 2] - p[b + 2]);
                return Math.Max(db, Math.Max(dg, dr));
            }

            /// <summary>How much a pixel stands out as a line: the smaller of its differences to the pixels either side.</summary>
            private float Line(int pixel, int outside, int inside) => Math.Min(Diff(pixel, outside), Diff(pixel, inside));

            /// <summary>
            /// How clearly the square's sides are lines, as a slot frame's are (as Shared/Links/IconCapture, but looking a
            /// line's width either side): for each pixel of a side, the smaller of its differences to the pixels that far
            /// outside and inside, averaged along the side. An icon's own edge is a step, not a line, so it scores low.
            /// The weakest side counts double, so a square needs all four, and a square with a side under MinSide scores 0.
            /// 0 too if the square isn't wholly in the picture.
            /// </summary>
            public float FrameScore(int left, int top, int size)
            {
                int right = left + size - 1, bottom = top + size - 1;
                if (left - _d < _x0 || top - _d < _y0 || right + _d >= _right || bottom + _d >= _bottom) return 0;
                int dx = _d * 4, dy = _d * _stride;
                // Side by side, stopping at the first too weak to be a frame's: most squares tried aren't frames.
                float l = SideScore(Index(left, top), _stride, dx, size);
                if (l < MinSide) return 0;
                float t = SideScore(Index(left, top), 4, dy, size);
                if (t < MinSide) return 0;
                float r = SideScore(Index(right, top), _stride, dx, size);
                if (r < MinSide) return 0;
                float b = SideScore(Index(left, bottom), 4, dy, size);
                if (b < MinSide) return 0;
                float weakest = Math.Min(Math.Min(l, r), Math.Min(t, b));
                return (l + r + t + b + weakest * 2) / 6;
            }

            /// <summary>A side's average line strength: <paramref name="size"/> pixels from <paramref name="start"/>,
            /// <paramref name="along"/> bytes apart, each against the pixels <paramref name="across"/> bytes either side.</summary>
            private float SideScore(int start, int along, int across, int size)
            {
                float sum = 0;
                for (int i = 0, at = start; i < size; i++, at += along) sum += Line(at, at - across, at + across);
                return sum / size;
            }

            /// <summary>How many of a side's pixels are lines (over <see cref="CoverLine"/>), from the <paramref name="skip"/>th on.</summary>
            private int SideCover(int start, int along, int across, int size, int skip)
            {
                int count = 0;
                for (int i = skip, at = start + skip * along; i < size; i++, at += along)
                    if (Line(at, at - across, at + across) > CoverLine) count++;
                return count;
            }

            /// <summary>
            /// Whether each side is a line nearly all along: a frame's sides are straight lines from corner to corner
            /// (at least 91 % of each side's pixels, the corners aside), where the world seen past the window's edge
            /// (cobblestone cracks, the scrollbar's edge) can score as well on average but is a line along only part of a
            /// side (63 % at most on its weakest). With corner marks (the Hero window's chain on bound items, which covers
            /// up to a third of the top and left sides from the corner: they scored 0.67 there, 0.91 or more elsewhere),
            /// the top and left sides are measured only past <see cref="CornerMarkShare"/> of their length.
            /// </summary>
            public bool Whole(int left, int top, int size)
            {
                int right = left + size - 1, bottom = top + size - 1;
                if (left - _d < _x0 || top - _d < _y0 || right + _d >= _right || bottom + _d >= _bottom) return false;
                int dx = _d * 4, dy = _d * _stride;
                int skip = _cornerMarks ? (int)Math.Round(size * CornerMarkShare) : 0;
                double marked = (size - skip) * MinCover, whole = size * MinCover;
                return SideCover(Index(left, top), _stride, dx, size, skip) >= marked
                    && SideCover(Index(left, top), 4, dy, size, skip) >= marked
                    && SideCover(Index(right, top), _stride, dx, size, 0) >= whole
                    && SideCover(Index(left, bottom), 4, dy, size, 0) >= whole;
            }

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
                        if (score > best && Whole(xx, yy, frame))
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
                        if (x < _x0 || y < _y0 || x >= _right || y >= _bottom) continue;
                        int i = Index(x, y);
                        float v = (_p[i] + _p[i + 1] + _p[i + 2]) / 3f;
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
