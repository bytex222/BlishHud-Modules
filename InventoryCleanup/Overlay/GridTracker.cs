using System;
using System.Collections.Generic;
using System.Linq;
using Bytex.ModuleShared;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>
    /// Keeps the inventory's slot grid from look to look, so something over a few slots (the game's tooltip, a menu, an
    /// item being dragged) hides only those slots' markers. Once read, the grid's places are kept, and each look checks
    /// which of its slots still show a frame there (<see cref="SlotReader.Check"/>); the covered ones are unseen, and the
    /// grid's rows and columns stay as they were, so the bags can still be laid out on it. This look's own read
    /// (<see cref="SlotReader.Read(SlotReader.Picture, int, int, SlotGridOnScreen)"/>) decides only whether the grid
    /// itself changed: frames where the grid has none (scrolled, dragged, resized) or more slots than it has (a bag put
    /// on, the window made bigger). Covering only ever takes slots away, and never moves them.
    /// No Blish HUD calls, so it can be tried on saved pictures.
    /// </summary>
    internal sealed class GridTracker
    {
        // A read with frames where the grid has none is the grid moving, unless at least this share of its slots are
        // still seen at their places: then the read went astray (it starts from the first slot, and follows rows down the
        // first column, so a tooltip over those can send it elsewhere), unless it reads the same for ShapeLooks looks.
        private const double KeepShare = 0.5;
        // Looks in a row a read of another shape must agree before it's taken in place of the grid, when it may be
        // misread: while steady (the camera behind the see-through window changes what's read), or with fewer slots.
        private const int ShapeLooks = 3;
        // Looks in a row the first read must agree, so a window still fading in isn't read half drawn.
        private const int FirstLooks = 2;
        // The emblem not found: the window is still there if at least this share of the grid's slots are at their places.
        private const double WindowShare = 0.3;
        // A pixel or two either way is the same place: frames are found at the best score near where they should be.
        private const int Near = 2;

        private SlotGridOnScreen _pending;
        private int _pendingLooks;

        /// <summary>The grid as last settled, with which slots were seen; null until a grid has been read.</summary>
        public SlotGridOnScreen Grid { get; private set; }

        /// <summary>
        /// A read of another shape is waiting for more looks to agree: the next looks must read the grid, even if its
        /// pixels haven't changed, or it never would be taken.
        /// </summary>
        public bool Pending => _pending != null;

        /// <summary>What the last <see cref="Settle"/> made of the look, for the log and the saved screenshots.</summary>
        public string LastDecision { get; private set; } = "";

        public void Reset()
        {
            Grid = null;
            _pending = null;
            _pendingLooks = 0;
        }

        /// <summary>Whether enough of the grid's slots are at their places for the window to be where it was.</summary>
        public bool StillThere(SlotReader.Picture picture)
        {
            if (Grid == null) return false;
            SlotReader.Check(picture, Grid, out int seen);
            return seen >= Math.Max(2, Cells(Grid) * WindowShare);
        }

        /// <summary>
        /// This look's grid: the kept grid with the slots seen this look, or the read when the grid has changed.
        /// </summary>
        /// <param name="read">This look's read; null if it found no grid.</param>
        /// <param name="steady">The cursor is away from the grid, so it can't be scrolled, dragged or resized: a slot not
        /// seen this look keeps what the last look saw (the camera turning behind the window, light to dark most of all,
        /// can hide a frame), and another shape is taken only after <see cref="ShapeLooks"/> looks.</param>
        /// <param name="cursor">The cursor, in the picture's pixels; null if unknown. A read that is the grid cut short at
        /// its edges (the window made smaller) is taken with the cursor off its slots, as no item tooltip is up then,
        /// though it's still near the grid (on the window's corner, having resized it).</param>
        /// <returns>The grid, or null if none of it can be seen; <c>moving</c> when its slots aren't where they were, so
        /// the last markers would be in the wrong places.</returns>
        public (SlotGridOnScreen grid, bool moving) Settle(SlotReader.Picture picture, SlotGridOnScreen read, bool steady,
            System.Drawing.Point? cursor = null)
        {
            var last = Grid;
            if (last == null)
            {
                // The window fades in, and its emblem matches long before its grid is drawn (the score doesn't change
                // with how faint it is): a read is taken only once the next look reads the same.
                if (read == null)
                {
                    _pending = null;
                    LastDecision = "no grid";
                    return (null, false);
                }
                if (Agreed(read) < FirstLooks)
                {
                    LastDecision = "first read, waiting for the next look";
                    return (null, false);
                }
                return Take(read, moving: false, "first read");
            }

            var check = SlotReader.Check(picture, last, out int seen);
            int cells = Cells(last);
            var (fit, readCells) = read == null ? (Fit.Covered, new HashSet<(int, int)>()) : Compare(last, read);
            string counts = $"{seen} of {cells} slots in place";

            if (fit == Fit.Same)
            {
                _pending = null;
                return Keep(check, steady, $"same grid, {counts}");
            }
            if (fit == Fit.Moved)
            {
                if (seen < cells * KeepShare) return Take(read, moving: true, $"moved, {counts}");
                if (Agreed(read) >= ShapeLooks) return Take(read, moving: true, $"moved (read {ShapeLooks} times), {counts}");
                return Keep(check, steady, $"read astray, kept, {counts}");
            }

            // Covered, grown or both, all at the grid's places. Another shape is taken only from a read that saw every
            // slot this look's check did, so it isn't missing any for being covered: more slots at once while the cursor
            // is on the grid (it's being resized, or a covered part came back); fewer only once the cursor's away (no
            // tooltip then), or once it's off the slots of a read that's the grid cut short at its edges (resized
            // smaller, the cursor left on the window's corner), and only after a few looks agree.
            if (read != null && Covers(check, readCells))
            {
                bool shrunk = fit == Fit.Covered && cursor is System.Drawing.Point c && !Over(read, c) && CutShort(last, read);
                bool take = fit == Fit.Grown && !steady
                            || (fit != Fit.Covered || steady || shrunk) && Agreed(read) >= ShapeLooks;
                if (take) return Take(read, moving: false, $"{fit.ToString().ToLowerInvariant()}, taken, {counts}");
            }
            if (seen == 0)
            {
                LastDecision = $"nothing in place, {counts}";
                return (null, false);
            }
            return Keep(check, steady, $"{fit.ToString().ToLowerInvariant()}, kept, {counts}");
        }

        /// <summary>The kept grid with this look's slots; while steady, a slot not seen keeps what the last look saw.</summary>
        private (SlotGridOnScreen, bool) Keep(SlotGridOnScreen check, bool steady, string decision)
        {
            if (steady)
                for (int r = 0; r < check.Rows.Count; r++)
                {
                    var row = check.Rows[r];
                    var old = Grid.Rows[r];
                    for (int c = 0; c < row.Count; c++)
                        if (!row.Seen[c])
                        {
                            row.Seen[c] = old.Seen[c];
                            row.Empty[c] = old.Empty[c];
                        }
                }
            Grid = check;
            LastDecision = decision;
            return (check, false);
        }

        private (SlotGridOnScreen, bool) Take(SlotGridOnScreen read, bool moving, string decision)
        {
            Grid = read;
            _pending = null;
            LastDecision = decision;
            return (read, moving);
        }

        /// <summary>How many looks in a row (this one included) have read a grid like this one.</summary>
        private int Agreed(SlotGridOnScreen read)
        {
            if (_pending != null && Agrees(_pending, read)) _pendingLooks++;
            else
            {
                _pending = read;
                _pendingLooks = 1;
            }
            return _pendingLooks;
        }

        private static bool Agrees(SlotGridOnScreen a, SlotGridOnScreen b) =>
            a.Rows.Count > 0 && b.Rows.Count > 0 && Math.Abs(a.Frame - b.Frame) <= 1
            && Math.Abs(a.Rows[0].Top - b.Rows[0].Top) <= 1 && Math.Abs(a.ColumnLefts[0] - b.ColumnLefts[0]) <= 1
            && ShapeOf(a) == ShapeOf(b);

        private static string ShapeOf(SlotGridOnScreen grid) =>
            grid.Columns + ":" + string.Join(",", grid.Rows.Select(r => (r.GapAbove ? "+" : "") + r.Count));

        private static int Cells(SlotGridOnScreen grid) => grid.Rows.Sum(r => r.Count);

        /// <summary>Whether the point is on the grid's slots (within the box round them all).</summary>
        private static bool Over(SlotGridOnScreen grid, System.Drawing.Point point)
        {
            if (grid.Rows.Count == 0 || grid.ColumnLefts.Count == 0) return false;
            int columns = Math.Min(grid.Columns, grid.ColumnLefts.Count);
            if (columns == 0) return false;
            int left = grid.ColumnLefts[0], right = grid.ColumnLefts[columns - 1] + grid.Frame;
            int top = grid.Rows[0].Top, bottom = grid.Rows[grid.Rows.Count - 1].Top + grid.Frame;
            return point.X >= left && point.X <= right && point.Y >= top && point.Y <= bottom;
        }

        /// <summary>
        /// Whether the read is the grid cut short at its right or bottom edge, as the window made smaller gives: its rows
        /// are the grid's first rows, each wholly seen and holding the grid row's slots up to the read's column count,
        /// with fewer columns or rows than the grid. Something over the slots (a tooltip, a menu) leaves unseen slots
        /// or cuts only some rows, not this.
        /// </summary>
        private static bool CutShort(SlotGridOnScreen grid, SlotGridOnScreen read)
        {
            int columns = read.Columns;
            if (read.Rows.Count == 0 || read.Rows.Count > grid.Rows.Count) return false;
            if (columns >= grid.Columns && read.Rows.Count == grid.Rows.Count) return false;
            for (int r = 0; r < read.Rows.Count; r++)
            {
                var row = read.Rows[r];
                if (Math.Abs(row.Top - grid.Rows[r].Top) > Near || row.GapAbove != grid.Rows[r].GapAbove) return false;
                if (row.Count != Math.Min(grid.Rows[r].Count, columns)) return false;
                for (int c = 0; c < row.Count; c++)
                    if (!row.Seen[c]) return false;
            }
            return true;
        }

        /// <summary>Every slot the check saw is one the read saw too.</summary>
        private static bool Covers(SlotGridOnScreen check, HashSet<(int, int)> readCells)
        {
            for (int r = 0; r < check.Rows.Count; r++)
                for (int c = 0; c < check.Rows[r].Count; c++)
                    if (check.Rows[r].Seen[c] && !readCells.Contains((r, c))) return false;
            return true;
        }

        private enum Fit
        {
            /// <summary>The read saw every slot of the grid, at its place, and nothing else.</summary>
            Same,
            /// <summary>The read saw some of the grid's slots, at their places, and nothing else.</summary>
            Covered,
            /// <summary>The read saw every slot of the grid at its place, and more beyond it.</summary>
            Grown,
            /// <summary>The read saw some of the grid's slots at their places, and more beyond it.</summary>
            Mixed,
            /// <summary>The read saw frames where the grid has none.</summary>
            Moved,
        }

        /// <summary>
        /// How the read fits the grid, and which of the grid's slots (row, column) it saw. Only the read's seen frames
        /// count: its other columns' places are guessed from the spacing.
        /// </summary>
        private static (Fit fit, HashSet<(int, int)> cells) Compare(SlotGridOnScreen grid, SlotGridOnScreen read)
        {
            var cells = new HashSet<(int, int)>();
            if (read.Rows.Count == 0 || Math.Abs(grid.Frame - read.Frame) > 1) return (Fit.Moved, cells);
            for (int k = 0; k < Math.Min(grid.ColumnLefts.Count, read.ColumnLefts.Count); k++)
                if (read.Rows.Any(r => k < r.Count && r.Seen[k]) && Math.Abs(read.ColumnLefts[k] - grid.ColumnLefts[k]) > Near)
                    return (Fit.Moved, cells);

            bool extra = false;
            foreach (var row in read.Rows)
            {
                int i = grid.Rows.FindIndex(r => Math.Abs(r.Top - row.Top) <= Near);
                if (i < 0)
                {
                    // A new row must be clear of the grid's: above or below them all (more rows shown), not across one
                    // of them or between them (scrolled).
                    bool across = grid.Rows.Any(r => Math.Abs(r.Top - row.Top) < grid.Frame);
                    bool between = row.Top > grid.Rows[0].Top && row.Top < grid.Rows[grid.Rows.Count - 1].Top;
                    if (across || between) return (Fit.Moved, cells);
                    extra = true;
                    continue;
                }
                for (int c = 0; c < row.Count; c++)
                {
                    if (!row.Seen[c]) continue;
                    if (c >= grid.Rows[i].Count) extra = true;
                    else cells.Add((i, c));
                }
            }
            bool missing = cells.Count < Cells(grid);
            var fit = missing ? extra ? Fit.Mixed : Fit.Covered : extra ? Fit.Grown : Fit.Same;
            return (fit, cells);
        }
    }
}
