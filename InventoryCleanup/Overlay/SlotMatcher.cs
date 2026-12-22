using System;
using System.Collections.Generic;
using System.Linq;
using Bytex.InventoryCleanup.Advice;
using Bytex.InventoryCleanup.Data;
using Bytex.ModuleShared;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>A marker to draw over one slot of the game's inventory.</summary>
    internal sealed class Mark
    {
        /// <summary>The slot's frame, in client area pixels.</summary>
        public System.Drawing.Rectangle Bounds;
        public Verdict Verdict;
        public string Name;
        /// <summary>Found by its icon rather than where the API says it is: it moved since the API's last update.</summary>
        public bool Moved;
        /// <summary>Items that look alike have different advice: the marker says to check.</summary>
        public bool Unsure;
        /// <summary>The item found, when it was found by its icon (0 if not known).</summary>
        public int ItemId;
        /// <summary>Where hovering shows the advice line, if more than <see cref="Bounds"/>: a list's whole row.</summary>
        public System.Drawing.Rectangle? HoverBounds;
    }

    /// <summary>An item the account has, that a slot may hold: its icon, and a small summary of it for a quick first sort.</summary>
    internal sealed class Candidate
    {
        public int ItemId;
        public int AssetId;
        public string Name;
        public Verdict Verdict;
        public BgraImage Icon;
        public float[] Signature;
        /// <summary>The same summary without the icon's top left corner, for slots that may have a chain there (<see cref="SlotMatcher.CornerMarks"/>).</summary>
        public float[] CornerSignature;
        /// <summary>The same summary leaving out more for the stack count (<see cref="SlotMatcher.WideCount"/>).</summary>
        public float[] WideSignature;
        /// <summary>Gear worn in another of the character's equipment templates, not in its bags: only the Hero window
        /// lists it (<see cref="SlotMatcher.UsesEquipped"/>), so no other grid takes a slot for it.</summary>
        public bool Equipped;
    }

    /// <summary>
    /// Says which item is in each visible slot: first by prediction, from the API's bags in their order laid out as the
    /// game lays them out (bags shown, each after its heading, or hidden, all slots in a run) and scrolled as far as the
    /// rows on screen show; then each slot is checked against its predicted item's icon. A slot that doesn't match (the
    /// API's copy is a few minutes old) is identified by its icon among the account's items.
    /// </summary>
    internal sealed class SlotMatcher
    {
        // An icon scores 0.00–0.02 against itself in a slot, at its exact place and size, and 0.1 or more against others.
        private const double Tolerance = 0.08;
        // A score this low is the icon: no need to try other places or sizes.
        private const double Sure = 0.02;
        // The size icons are drawn at differs from the expected one by a pixel or so (63 px, not 62, at 1080p Larger),
        // and a slot's centre is off by up to a pixel as the slot pitch is fractional: both are tried around the guess.
        private const int SizeSpread = 2;
        private static readonly (int dx, int dy)[] Nudges =
            { (0, 0), (-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, -1), (-1, 1), (1, 1) };

        // The icon size that last matched, tried first.
        private int _size;
        // Slots checked to choose the layout and scroll.
        private const int LayoutSamples = 12;
        // A layout whose checked slots all agree, at least this many, is taken at once.
        private const int SureLayoutTested = 3;
        // Scoring a layout: a slot's icon matching counts 1 (else -1), an empty slot where one's predicted this, a
        // filled one where it's predicted empty this against; the last layout gets this on top, to win a tie.
        private const double EmptyAgrees = 0.25, EmptyButItem = 0.5, LastLayoutBonus = 0.5;
        // The best layout is taken only with a score of at least this, and this share of the slots checked.
        private const double MinLayoutScore = 1.5, MinLayoutShare = 0.5;
        // At the guessed place and size, the right icon scores 0.03–0.15 and others 0.59 or more: over this, it's not it.
        private const double QuickReject = 0.4;
        // Nearest candidates by summary that are checked properly.
        private const int Shortlist = 4;
        private const int SignatureCells = 6;

        private (int place, bool shown, int columns, int offset)? _lastLayout;
        private IReadOnlyList<Place> _lastPlaces;
        // Slots identified by their look, by a summary of their pixels: the same look is the same item.
        private readonly Dictionary<long, Candidate> _identified = new Dictionary<long, Candidate>();
        private IReadOnlyList<Candidate> _identifiedFor;

        // What's been worked out about each slot on screen, kept while its pixels stay the same (see SlotMemo).
        private Dictionary<System.Drawing.Rectangle, SlotMemo> _memos = new Dictionary<System.Drawing.Rectangle, SlotMemo>();
        private const int PrintCells = 8;
        // A slot looks the same as last time if no sample moved more than this, and on average less than PrintMeanChange.
        private const int PrintMaxChange = 16;
        private const double PrintMeanChange = 4;

        /// <summary>
        /// One slot's scores against items' icons and what it was identified as, kept between looks while the slot's
        /// pixels (a few samples of its inside) don't change, so a still inventory isn't scored again.
        /// </summary>
        private sealed class SlotMemo
        {
            public byte[] Print;
            public readonly Dictionary<int, double> Scores = new Dictionary<int, double>();
            public readonly Dictionary<int, double> Contrasts = new Dictionary<int, double>();
            public bool Identified;
            public Candidate Found;
        }

        /// <summary>
        /// A slot whose icon matches with less than this share of the icon's own contrast is under something see-through
        /// (the game's tooltips are): its marker would be drawn over that, so it gets none. The score alone can't tell, as
        /// it ignores brightness and contrast.
        /// </summary>
        public const double DimContrast = 0.6;

        /// <summary>The last look's slots whose item was found but under something see-through (<see cref="DimContrast"/>): not marked.</summary>
        public HashSet<System.Drawing.Rectangle> LastCovered { get; private set; } = new HashSet<System.Drawing.Rectangle>();

        /// <summary>How many of the last look's slots didn't match what the API says is there.</summary>
        public int LastMismatches { get; private set; }

        /// <summary>How many icon scores the last look worked out (the rest came from slots that hadn't changed).</summary>
        public int LastScored { get; private set; }

        /// <summary>
        /// The slots may have a mark over the icon's top left corner (the Hero window's chain on bound items): that
        /// corner is left out of the scores and the summaries, or bound items' icons don't match.
        /// </summary>
        public bool CornerMarks;

        /// <summary>
        /// The stack count covers more of the icon (the vendor's list: smaller icons, the count as big): more is left out
        /// of the scores and the summaries, or stacks of 100 and more don't match. Not together with <see cref="CornerMarks"/>.
        /// </summary>
        public bool WideCount;

        /// <summary>Slots may hold gear worn in another equipment template (<see cref="Candidate.Equipped"/>): the Hero window's.</summary>
        public bool UsesEquipped;

        /// <summary>
        /// The advice the overlay doesn't mark: a slot predicted to hold such an item isn't checked, and such items aren't
        /// among those a slot is identified as (a slot holding one is left unmarked).
        /// </summary>
        public AdviceSet Hidden;
        private AdviceSet _identifiedHidden;

        private bool IsHidden(Verdict verdict) => verdict != null && Hidden.Contains(verdict.Advice);

        /// <summary>Whether the last look's layout was found: bags shown or hidden, and the first visible row in it.</summary>
        public string LastLayoutText => _lastLayout is var (place, shown, columns, offset) && _lastPlaces != null && place < _lastPlaces.Count
            ? $"{_lastPlaces[place].Name}, {(_lastPlaces[place].Kind == PlaceKind.Character ? $"bags {(shown ? "shown" : "hidden")}, " : "")}{columns} columns, from row {offset + 1}"
            : LastLayoutWhy == null ? "no layout" : $"no layout ({LastLayoutWhy})";

        /// <summary>Why the last look found no layout, for the log and the screenshots.</summary>
        public string LastLayoutWhy { get; private set; }

        /// <summary>The kind of place the last look's layout was in (the bank or the material storage, in a vault pane); null without one.</summary>
        public PlaceKind? LastPlaceKind
        {
            get
            {
                var places = _lastPlaces;
                return _lastLayout is var (place, _, _, _) && places != null && place < places.Count ? places[place].Kind : (PlaceKind?)null;
            }
        }

        /// <summary>A material storage slot with none stored: the game draws its icon faintly, and it's never marked.</summary>
        private static bool Ghost(Slot slot) => slot.Place?.Kind == PlaceKind.Materials && slot.Count == 0;

        /// <param name="places">The places the grid may show, each laid out as the game does: a character's bags (shown or
        /// hidden), the bank's tabs or the material storage's categories (always under their headings).</param>
        /// <param name="shared">The account's shared inventory slots, shown above a character's bags; null if none.</param>
        public List<Mark> Match(BgraImage image, SlotGridOnScreen grid, int iconSize, IReadOnlyList<Place> places,
            Func<int, BgraImage> iconOf, IReadOnlyList<Candidate> candidates, Place shared = null)
        {
            StartLook(candidates, iconSize);
            UpdateMemos(image, grid);
            int columns = grid.Columns;
            if (!SamePlaces(places, _lastPlaces)) _lastLayout = null; // another character's bags
            _lastPlaces = places;
            if (places.Count == 0) LastLayoutWhy = "the character isn't in the account's data";
            var layout = places.Count == 0 ? null : ChooseLayout(image, grid, iconSize, places, shared, columns, iconOf);
            var marks = new List<Mark>();
            var covered = new HashSet<System.Drawing.Rectangle>();
            int mismatches = 0;

            for (int r = 0; r < grid.Rows.Count; r++)
            {
                var row = grid.Rows[r];
                for (int c = 0; c < row.Count; c++)
                {
                    if (!row.Seen[c] || row.Empty[c]) continue;
                    var bounds = grid.SlotBounds(r, c);
                    int cx = bounds.X + bounds.Width / 2, cy = bounds.Y + bounds.Height / 2;

                    var memo = MemoAt(bounds);
                    var predicted = layout?[r]?.ElementAtOrDefault(c);
                    if (predicted != null && Ghost(predicted)) continue;
                    // Its advice isn't marked: neither checked nor looked for.
                    if (predicted != null && !predicted.IsEmpty && IsHidden(predicted.Verdict)) continue;
                    var predictedIcon = predicted == null || predicted.IsEmpty ? null : iconOf(predicted.ItemId);
                    if (predictedIcon != null && ScoreSlot(image, memo, predicted.ItemId, predictedIcon, cx, cy, iconSize) <= Tolerance)
                    {
                        if (Dimmed(image, memo, predicted.ItemId, predictedIcon, cx, cy, iconSize)) covered.Add(bounds);
                        else if (predicted.Verdict != null)
                            marks.Add(new Mark { Bounds = bounds, Verdict = predicted.Verdict, Name = NameOf(candidates, predicted.ItemId) });
                        continue;
                    }

                    var found = Identify(image, memo, cx, cy, iconSize, candidates);
                    if (found != null && Dimmed(image, memo, found.ItemId, found.Icon, cx, cy, iconSize))
                    {
                        // Under a tooltip: neither marked nor counted against the API's copy.
                        covered.Add(bounds);
                        continue;
                    }
                    // An item whose icon is still loading isn't one the API got wrong.
                    if (predictedIcon != null || predicted == null || predicted.IsEmpty) mismatches++;
                    if (found?.Verdict == null) continue;
                    marks.Add(MarkFor(bounds, found, candidates, moved: layout != null));
                }
            }
            LastMismatches = mismatches;
            LastCovered = covered;
            return marks;
        }

        /// <summary>
        /// Says which item each of a list's icons is (the vendor's Sell tab: only icons, no layout to predict), among
        /// the account's items, the character's first.
        /// </summary>
        /// <param name="places">Where the list's items should be (the character's bags and the shared slots); an item
        /// found that isn't in them moved since the API's last update.</param>
        /// <param name="inferred">Where more icons may be, or none (<see cref="ListOnScreen.Inferred"/>): nothing found at
        /// one doesn't count as a mismatch.</param>
        public List<Mark> MatchList(BgraImage image, IReadOnlyList<System.Drawing.Rectangle> icons, int iconSize, IEnumerable<Place> places,
            IReadOnlyList<Candidate> candidates, IReadOnlyList<System.Drawing.Rectangle> inferred = null)
        {
            var all = inferred == null ? icons : icons.Concat(inferred).ToList();
            StartLook(candidates, iconSize);
            UpdateMemos(image, all);
            var own = new HashSet<int>(places.Where(p => p != null).SelectMany(p => p.Slots).Where(s => !s.IsEmpty).Select(s => s.ItemId));
            var marks = new List<Mark>();
            var covered = new HashSet<System.Drawing.Rectangle>();
            int mismatches = 0;
            for (int i = 0; i < all.Count; i++)
            {
                var bounds = all[i];
                var memo = MemoAt(bounds);
                int cx = bounds.X + bounds.Width / 2, cy = bounds.Y + bounds.Height / 2;
                var found = Identify(image, memo, cx, cy, iconSize, candidates);
                if (found != null && Dimmed(image, memo, found.ItemId, found.Icon, cx, cy, iconSize))
                {
                    covered.Add(bounds);
                    continue;
                }
                bool mine = found != null && (own.Contains(found.ItemId) || found.Equipped);
                // Not found, or not in the bags: the API's copy is behind (or the icon is still loading). With some advice
                // hidden, an item not found is likely one of those, not looked for.
                if (found == null ? Hidden.IsEmpty && i < icons.Count : !mine) mismatches++;
                if (found?.Verdict == null) continue;
                marks.Add(MarkFor(bounds, found, candidates, moved: !mine));
            }
            LastMismatches = mismatches;
            LastCovered = covered;
            return marks;
        }

        /// <summary>A look's start: identifications forgotten if the candidates changed, the size to try first kept near the expected one.</summary>
        private void StartLook(IReadOnlyList<Candidate> candidates, int iconSize)
        {
            if (!ReferenceEquals(candidates, _identifiedFor) || Hidden != _identifiedHidden)
            {
                _identified.Clear();
                _identifiedFor = candidates;
                _identifiedHidden = Hidden;
                foreach (var memo in _memos.Values)
                {
                    memo.Identified = false;
                    memo.Found = null;
                }
            }
            if (Math.Abs(_size - iconSize) > SizeSpread) _size = iconSize;
            LastScored = 0;
        }

        /// <summary>The marker for an item identified by its icon; unsure if another of the account's items looks the same with different advice.</summary>
        private static Mark MarkFor(System.Drawing.Rectangle bounds, Candidate found, IReadOnlyList<Candidate> candidates, bool moved)
        {
            var alike = candidates.Where(k => k.AssetId == found.AssetId && k.ItemId != found.ItemId && k.Verdict != null
                                              && k.Verdict.Advice != found.Verdict.Advice).ToList();
            return new Mark
            {
                Bounds = bounds,
                Verdict = found.Verdict,
                ItemId = found.ItemId,
                Name = alike.Count == 0 ? found.Name : string.Join(" or ", new[] { found.Name }.Concat(alike.Select(a => a.Name)).Distinct()),
                Moved = moved,
                Unsure = alike.Count > 0,
            };
        }

        // ---- Prediction ----

        /// <summary>
        /// The API's slots for each visible row, in the layout and scroll that fit what's on screen best; null if none
        /// fits. Rows must match in slot count and in where the bag headings are; then the icons decide.
        /// </summary>
        private List<Slot>[] ChooseLayout(BgraImage image, SlotGridOnScreen grid, int iconSize, IReadOnlyList<Place> places, Place shared, int columns,
            Func<int, BgraImage> iconOf)
        {
            // The last layout first: if it still fits and every slot checked matches, it's the one (the usual case).
            if (_lastLayout is var (lastPlace, lastShown, lastColumns, lastOffset) && lastColumns == columns && lastPlace < places.Count)
            {
                var model = Model(places[lastPlace], columns, lastShown, shared);
                if (lastOffset + grid.Rows.Count <= model.Count && Fits(grid, model, lastOffset, out _))
                {
                    var rows = model.Skip(lastOffset).Take(grid.Rows.Count).Select(m => m.Slots).ToArray();
                    var (_, tested, wrong) = ScoreLayout(image, grid, iconSize, rows, iconOf);
                    if (tested >= 2 && wrong == 0) return rows;
                }
            }

            List<Slot>[] best = null;
            (int, bool, int, int)? bestKey = null;
            double bestScore = double.MinValue;
            int bestTested = 0;

            // Every layout that fits, the likeliest first: the last one's place and bag mode, scrolled the least from it
            // (after a scroll the inventory is usually a few rows from where it was). Only a character's bags can be
            // hidden; the bank's tabs and the material storage's categories always have their headings.
            var models = new Dictionary<(int place, bool shown), List<ModelRow>>();
            for (int p = 0; p < places.Count; p++)
            {
                models[(p, true)] = Model(places[p], columns, true, shared);
                if (places[p].Kind == PlaceKind.Character) models[(p, false)] = Model(places[p], columns, false, shared);
            }
            var last = _lastLayout;
            var tries = models.SelectMany(m => Enumerable.Range(0, Math.Max(0, m.Value.Count - grid.Rows.Count + 1))
                    .Select(offset => (place: m.Key.place, shown: m.Key.shown, offset)))
                .OrderBy(k => last is var (p, s, _, _) && p == k.place && s == k.shown ? 0 : 1)
                .ThenBy(k => last is var (_, _, _, o) ? Math.Abs(k.offset - o) : k.offset);
            string firstMisfit = null;
            bool anyTried = false;
            foreach (var (place, shown, offset) in tries)
            {
                var model = models[(place, shown)];
                anyTried = true;
                if (!Fits(grid, model, offset, out string why))
                {
                    // The likeliest layout's reason, for the log.
                    if (firstMisfit == null) firstMisfit = $"{places[place].Name}, bags {(shown ? "shown" : "hidden")}, from row {offset + 1}: {why}";
                    continue;
                }
                var rows = model.Skip(offset).Take(grid.Rows.Count).Select(m => m.Slots).ToArray();
                var (score, tested, wrong) = ScoreLayout(image, grid, iconSize, rows, iconOf);
                // Every slot checked agrees, and enough were: taken without trying the rest.
                if (tested >= SureLayoutTested && wrong == 0)
                {
                    _lastLayout = (place, shown, columns, offset);
                    return rows;
                }
                // The last layout wins a tie: the inventory rarely changes between looks.
                if (_lastLayout == (place, shown, columns, offset)) score += LastLayoutBonus;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = rows;
                    bestKey = (place, shown, columns, offset);
                    bestTested = tested;
                }
            }

            // Most of the slots checked must match; with no icons to check, only a layout that alone fits is taken.
            if (best == null || bestTested > 0 && bestScore < Math.Max(MinLayoutScore, bestTested * MinLayoutShare))
            {
                _lastLayout = null;
                LastLayoutWhy = best != null ? $"best scored {bestScore:0.##} with {bestTested} icons checked"
                    : !anyTried ? $"the bags have fewer rows than the {grid.Rows.Count} on screen"
                    : "none fit the rows; " + firstMisfit;
                return null;
            }
            _lastLayout = bestKey;
            return best;
        }

        private sealed class ModelRow
        {
            public List<Slot> Slots;
            /// <summary>There's more than a slot's spacing above it on screen: a heading, or the shared slots' extra room.</summary>
            public bool GapAbove;
            /// <summary>The first bag row under the shared slots: a gap above it is expected, but whether one is read there
            /// (a heading with bags shown, a few pixels without) isn't relied on.</summary>
            public bool EitherGap;
        }

        /// <summary>A place's slots in rows, as the game lays them out at this width: each section (bag, bank tab, material
        /// category) under its heading, or a character's bags hidden, every slot in one run. A character's inventory
        /// starts with the account's shared inventory slots, in rows of their own above the bags.</summary>
        private static List<ModelRow> Model(Place place, int columns, bool bagsShown, Place shared)
        {
            var rows = new List<ModelRow>();
            if (columns <= 0) return rows;
            var sharedSlots = place.Kind == PlaceKind.Character && shared != null ? shared.Slots.ToList() : new List<Slot>();
            for (int start = 0; start < sharedSlots.Count; start += columns)
                rows.Add(new ModelRow { Slots = sharedSlots.Skip(start).Take(columns).ToList(), GapAbove = start == 0 });
            bool afterShared = sharedSlots.Count > 0;
            if (bagsShown)
            {
                foreach (var bag in place.Sections)
                    for (int start = 0; start < bag.Slots.Count; start += columns)
                    {
                        rows.Add(new ModelRow { Slots = bag.Slots.Skip(start).Take(columns).ToList(), GapAbove = start == 0, EitherGap = afterShared });
                        afterShared = false;
                    }
            }
            else
            {
                var all = place.Sections.SelectMany(s => s.Slots).ToList();
                for (int start = 0; start < all.Count; start += columns)
                    rows.Add(new ModelRow { Slots = all.Skip(start).Take(columns).ToList(), GapAbove = afterShared && start == 0, EitherGap = afterShared && start == 0 });
            }
            return rows;
        }

        /// <param name="why">Why it doesn't fit (the first row that disagrees); null if it fits.</param>
        private static bool Fits(SlotGridOnScreen grid, List<ModelRow> model, int offset, out string why)
        {
            why = null;
            for (int i = 0; i < grid.Rows.Count; i++)
            {
                var row = grid.Rows[i];
                var predicted = model[offset + i];
                // Only the run of slots seen from the left counts: past a slot covered by a menu or a tooltip, the
                // menu's own box can pass for a frame or two, and the row can look shorter than it is.
                int solid = 0;
                while (solid < row.Count && row.Seen[solid]) solid++;
                if (solid > predicted.Slots.Count)
                {
                    why = $"row {i + 1} has {solid} slots, {predicted.Slots.Count} expected";
                    return false;
                }
                // A row read shorter than the layout's says nothing: the windows are see-through, so empty slots at a
                // row's end can go unseen against a bright background (snow), as can slots under a tooltip there, with
                // bags shown or hidden. The headings and the icons tell the layouts apart.
                // The first visible row's heading may be scrolled out of sight, so only later rows are checked.
                if (i > 0 && !predicted.EitherGap && row.GapAbove != predicted.GapAbove)
                {
                    why = $"row {i + 1} {(row.GapAbove ? "has a heading above, none" : "has no heading above, one")} expected";
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// How well the icon matches the slot centred near (cx, cy): the best of the places a pixel around it, at the
        /// size that last matched and then the sizes around the expected one; it stops at a sure match.
        /// </summary>
        private double Score(BgraImage image, BgraImage icon, int cx, int cy, int iconSize)
        {
            double best = double.MaxValue;
            foreach (int size in SizesToTry(iconSize))
                foreach (var (dx, dy) in Nudges)
                {
                    double score = IconFinder.ScoreAt(image, icon, cx + dx, cy + dy, size, cornerMark: CornerMarks, wideCount: WideCount);
                    if (double.IsNaN(score)) return score;
                    if (score < best) best = score;
                    if (score <= Sure)
                    {
                        _size = size;
                        return score;
                    }
                }
            return best;
        }

        private IEnumerable<int> SizesToTry(int iconSize)
        {
            yield return _size;
            for (int d = 0; d <= SizeSpread; d++)
            {
                if (iconSize + d != _size) yield return iconSize + d;
                if (d > 0 && iconSize - d != _size) yield return iconSize - d;
            }
        }

        /// <returns>The score, how many icons were checked, and how many slots didn't agree with the layout.</returns>
        private (double score, int tested, int wrong) ScoreLayout(BgraImage image, SlotGridOnScreen grid, int iconSize, List<Slot>[] rows,
            Func<int, BgraImage> iconOf)
        {
            // Slots spread over the visible rows.
            var spots = new List<(int r, int c)>();
            for (int r = 0; r < grid.Rows.Count; r++)
                for (int c = 0; c < grid.Rows[r].Count; c++)
                    spots.Add((r, c));
            int step = Math.Max(1, spots.Count / (LayoutSamples * 2));

            double score = 0;
            int tested = 0, wrong = 0;
            for (int k = 0; k < spots.Count && tested < LayoutSamples; k += step)
            {
                var (r, c) = spots[k];
                if (!grid.Rows[r].Seen[c] || c >= rows[r].Count) continue;
                var predicted = rows[r][c];
                if (Ghost(predicted)) continue; // drawn faintly: neither for nor against
                bool empty = grid.Rows[r].Empty[c];
                if (predicted.IsEmpty)
                {
                    score += empty ? EmptyAgrees : -EmptyAgrees;
                    if (!empty) wrong++;
                    continue;
                }
                if (empty)
                {
                    score -= EmptyButItem;
                    wrong++;
                    continue;
                }
                var icon = iconOf(predicted.ItemId);
                if (icon == null) continue;
                var bounds = grid.SlotBounds(r, c);
                int cx = bounds.X + bounds.Width / 2, cy = bounds.Y + bounds.Height / 2;
                var memo = MemoAt(bounds);
                // A wrong layout's icons are far off: one score where it should be says so, without trying every place
                // and size around it (which only a near miss needs).
                bool matches = (memo == null || !memo.Scores.ContainsKey(predicted.ItemId))
                               && IconFinder.ScoreAt(image, icon, cx, cy, _size > 0 ? _size : iconSize) > QuickReject
                    ? false
                    : ScoreSlot(image, memo, predicted.ItemId, icon, cx, cy, iconSize) <= Tolerance;
                score += matches ? 1 : -1;
                if (!matches) wrong++;
                tested++;
            }
            return (score, tested, wrong);
        }

        // ---- Identification ----

        /// <summary>The account's item the slot's icon is, or null: the few whose summaries are nearest, checked properly.</summary>
        private Candidate Identify(BgraImage image, SlotMemo memo, int cx, int cy, int iconSize, IReadOnlyList<Candidate> candidates)
        {
            if (memo != null && memo.Identified) return memo.Found;
            var found = IdentifyNow(image, memo, cx, cy, iconSize, candidates);
            if (memo != null)
            {
                memo.Identified = true;
                memo.Found = found;
            }
            return found;
        }

        private Candidate IdentifyNow(BgraImage image, SlotMemo memo, int cx, int cy, int iconSize, IReadOnlyList<Candidate> candidates)
        {
            if (candidates.Count == 0) return null;
            var signature = SignatureOfSlot(image, cx, cy, iconSize, CornerMarks, WideCount);
            if (signature == null) return null;
            long key = Hash(signature);
            if (_identified.TryGetValue(key, out var known)) return known;

            Candidate found = null;
            double best = Tolerance;
            float[] Of(Candidate k) => CornerMarks ? k.CornerSignature : WideCount ? k.WideSignature : k.Signature;
            foreach (var candidate in candidates.Where(k => Of(k) != null && (UsesEquipped || !k.Equipped) && !IsHidden(k.Verdict))
                         .OrderBy(k => Distance(Of(k), signature)).Take(Shortlist))
            {
                double score = ScoreSlot(image, memo, candidate.ItemId, candidate.Icon, cx, cy, iconSize);
                if (score <= best)
                {
                    best = score;
                    found = candidate;
                }
            }
            _identified[key] = found;
            return found;
        }

        // ---- Slots that haven't changed ----

        /// <summary>The icon's score in the slot, from the slot's memo if it was worked out while the slot looked the same.</summary>
        private double ScoreSlot(BgraImage image, SlotMemo memo, int itemId, BgraImage icon, int cx, int cy, int iconSize)
        {
            if (memo != null && memo.Scores.TryGetValue(itemId, out double known)) return known;
            double score = Score(image, icon, cx, cy, iconSize);
            LastScored++;
            if (memo != null && !double.IsNaN(score)) memo.Scores[itemId] = score;
            return score;
        }

        /// <summary>
        /// Whether the slot's icon, found to be this item, is drawn with much less contrast than the icon has: something
        /// see-through is over it (<see cref="DimContrast"/>). From the slot's memo if worked out while it looked the same.
        /// </summary>
        private bool Dimmed(BgraImage image, SlotMemo memo, int itemId, BgraImage icon, int cx, int cy, int iconSize)
        {
            if (icon == null) return false;
            if (memo == null || !memo.Contrasts.TryGetValue(itemId, out double contrast))
            {
                contrast = IconFinder.ContrastAt(image, icon, cx, cy, _size > 0 ? _size : iconSize, cornerMark: CornerMarks, wideCount: WideCount);
                if (memo != null) memo.Contrasts[itemId] = contrast;
            }
            return contrast < DimContrast;
        }

        /// <summary>
        /// The spread of the slot's brightness samples this look (its contrast), or null for a slot not seen filled: a
        /// slot's spread falling well below what it was when its item was found means something see-through came over it.
        /// </summary>
        public double? SpreadAt(System.Drawing.Rectangle bounds)
        {
            var print = MemoAt(bounds)?.Print;
            if (print == null || print.Length == 0) return null;
            double sum = 0, squares = 0;
            foreach (byte b in print)
            {
                sum += b;
                squares += b * b;
            }
            double mean = sum / print.Length;
            return Math.Sqrt(Math.Max(0, squares / print.Length - mean * mean));
        }

        private SlotMemo MemoAt(System.Drawing.Rectangle bounds) => _memos.TryGetValue(bounds, out var memo) ? memo : null;

        /// <summary>
        /// A memo for each seen, filled slot: the last look's, if the slot is at the same place and looks the same, else a
        /// new one. Memos of slots not on screen now are dropped.
        /// </summary>
        private void UpdateMemos(BgraImage image, SlotGridOnScreen grid)
        {
            var slots = new List<System.Drawing.Rectangle>();
            for (int r = 0; r < grid.Rows.Count; r++)
            {
                var row = grid.Rows[r];
                for (int c = 0; c < row.Count; c++)
                    if (row.Seen[c] && !row.Empty[c]) slots.Add(grid.SlotBounds(r, c));
            }
            UpdateMemos(image, slots);
        }

        private void UpdateMemos(BgraImage image, IEnumerable<System.Drawing.Rectangle> slots)
        {
            var memos = new Dictionary<System.Drawing.Rectangle, SlotMemo>();
            foreach (var bounds in slots)
            {
                var print = PrintOf(image, bounds);
                if (print == null) continue;
                memos[bounds] = _memos.TryGetValue(bounds, out var old) && Same(old.Print, print) ? old : new SlotMemo { Print = print };
            }
            _memos = memos;
        }

        /// <summary>A slot's inside, as the brightness of a few pixels in a grid; null if it's not wholly in the picture.</summary>
        private static byte[] PrintOf(BgraImage image, System.Drawing.Rectangle bounds)
        {
            int inset = Math.Max(3, bounds.Width / 8);
            int left = bounds.X + inset, top = bounds.Y + inset, size = bounds.Width - inset * 2;
            if (size < PrintCells || left < 0 || top < 0 || left + size > image.Width || top + size > image.Height) return null;
            var print = new byte[PrintCells * PrintCells];
            var p = image.Pixels;
            for (int y = 0; y < PrintCells; y++)
                for (int x = 0; x < PrintCells; x++)
                {
                    int i = ((top + y * size / PrintCells) * image.Width + left + x * size / PrintCells) * 4;
                    print[y * PrintCells + x] = (byte)((p[i] + p[i + 1] + p[i + 2]) / 3);
                }
            return print;
        }

        private static bool Same(byte[] a, byte[] b)
        {
            int total = 0;
            for (int i = 0; i < a.Length; i++)
            {
                int d = Math.Abs(a[i] - b[i]);
                if (d > PrintMaxChange) return false;
                total += d;
            }
            return total <= PrintMeanChange * a.Length;
        }

        private static bool SamePlaces(IReadOnlyList<Place> a, IReadOnlyList<Place> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            // The same places read again (a refresh) keep the last layout: only another character or kind of place drops it.
            for (int i = 0; i < a.Count; i++)
                if (a[i].Kind != b[i].Kind || a[i].Name != b[i].Name) return false;
            return true;
        }

        private static string NameOf(IReadOnlyList<Candidate> candidates, int itemId) =>
            candidates.FirstOrDefault(k => k.ItemId == itemId)?.Name;

        /// <summary>
        /// A small summary of an icon: its colours averaged over a 6 × 6 grid, leaving out the top right where the stack
        /// count is written, made zero-mean and unit-length so the inventory's slight darkening doesn't matter.
        /// </summary>
        public static float[] SignatureOfIcon(BgraImage icon, bool skipCorner = false, bool wideCount = false) =>
            Signature(icon, 0, 0, icon.Width, requireOpaque: true, skipCorner, wideCount);

        private static float[] SignatureOfSlot(BgraImage image, int cx, int cy, int iconSize, bool skipCorner, bool wideCount)
        {
            int left = cx - iconSize / 2, top = cy - iconSize / 2;
            if (left < 0 || top < 0 || left + iconSize > image.Width || top + iconSize > image.Height) return null;
            return Signature(image, left, top, iconSize, requireOpaque: false, skipCorner, wideCount);
        }

        private static float[] Signature(BgraImage image, int left, int top, int size, bool requireOpaque, bool skipCorner, bool wideCount)
        {
            int corner = skipCorner ? IconFinder.CornerMarkSize(size) : 0;
            var sums = new double[SignatureCells * SignatureCells * 3];
            var counts = new int[SignatureCells * SignatureCells];
            var (border, countLeft, countBottom) = IconFinder.SlotMaskBounds(size, wideCount);
            var p = image.Pixels;
            for (int y = border; y < size - border; y++)
                for (int x = border; x < size - border; x++)
                {
                    if (x >= countLeft && y < countBottom) continue; // the stack count
                    if (x < corner && y < corner) continue; // a bound item's chain
                    int i = ((top + y) * image.Width + left + x) * 4;
                    if (requireOpaque && p[i + 3] <= 250) continue;
                    int cell = y * SignatureCells / size * SignatureCells + x * SignatureCells / size;
                    sums[cell * 3] += p[i];
                    sums[cell * 3 + 1] += p[i + 1];
                    sums[cell * 3 + 2] += p[i + 2];
                    counts[cell]++;
                }

            var values = new float[sums.Length];
            double mean = 0;
            int used = 0;
            for (int cell = 0; cell < counts.Length; cell++)
            {
                if (counts[cell] == 0) continue;
                for (int ch = 0; ch < 3; ch++) mean += values[cell * 3 + ch] = (float)(sums[cell * 3 + ch] / counts[cell]);
                used += 3;
            }
            if (used == 0) return null;
            mean /= used;
            double norm = 0;
            for (int cell = 0; cell < counts.Length; cell++)
                for (int ch = 0; ch < 3; ch++)
                {
                    float v = counts[cell] == 0 ? 0 : (float)(values[cell * 3 + ch] - mean);
                    values[cell * 3 + ch] = v;
                    norm += v * v;
                }
            if (norm <= 0) return values;
            float scale = (float)(1 / Math.Sqrt(norm));
            for (int i = 0; i < values.Length; i++) values[i] *= scale;
            return values;
        }

        private static double Distance(float[] a, float[] b)
        {
            double dot = 0;
            for (int i = 0; i < a.Length; i++) dot += a[i] * b[i];
            return 1 - dot;
        }

        /// <summary>The summary, coarsely rounded: slots that look the same get the same key.</summary>
        private static long Hash(float[] signature)
        {
            unchecked
            {
                long hash = 1469598103934665603;
                foreach (float v in signature) hash = (hash ^ (long)Math.Round(v * 40)) * 1099511628211;
                return hash;
            }
        }
    }
}
