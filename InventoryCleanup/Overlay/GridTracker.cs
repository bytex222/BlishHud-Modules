using System;
using System.Collections.Generic;
using System.Linq;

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
        // The emblem not found: the window is still there if at least this share of the grid's slots are at their places.
        private const double WindowShare = 0.3;
        // A pixel or two either way is the same place: frames are found at the best score near where they should be.
        private const int Near = 2;

        private SlotGridOnScreen _pending;
        private int _pendingLooks;

        /// <summary>The grid as last settled, with which slots were seen; null until a grid has been read.</summary>
        public SlotGridOnScreen Grid { get; private set; }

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
        /// <returns>The grid, or null if none of it can be seen; <c>moving</c> when its slots aren't where they were, so
        /// the last markers would be in the wrong places.</returns>
        public (SlotGridOnScreen grid, bool moving) Settle(SlotReader.Picture picture, SlotGridOnScreen read, bool steady)
        {
            var last = Grid;
            if (last == null)
            {
                LastDecision = read == null ? "no grid" : "first read";
                Grid = read;
                return (read, false);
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
            // tooltip then) and only after a few looks agree.
            if (read != null && Covers(check, readCells))
            {
                bool take = fit == Fit.Grown && !steady
                            || (fit != Fit.Covered || steady) && Agreed(read) >= ShapeLooks;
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
