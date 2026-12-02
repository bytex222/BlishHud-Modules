using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Blish_HUD;
using Bytex.InventoryCleanup.Data;
using Bytex.ModuleShared;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>What the watcher reads, read again on every look.</summary>
    internal sealed class WatchOptions
    {
        public Func<bool> Enabled;
        /// <summary>Whether there's anything to show in the inventory at all (the markers or the toggle): if not, it doesn't look.</summary>
        public Func<bool> Wanted;
        public Func<bool> SaveScreenshots;
        public string ScreenshotDirectory;
        /// <summary>Called (off the update thread) when a look for the inventory found nothing and the player asked to be told.</summary>
        public Func<bool> NotifyNotFound;
        public Action NotFound;
    }

    /// <summary>
    /// Looks at the game while the inventory is open: finds the inventory window by its emblem (as Quick Item does) and
    /// its Deposit All Materials button, for the overlay's buttons; and while Display in Inventory is on, reads its slot
    /// grid, works out which item is in each visible slot (predicted from the API, checked against the icons) and gives
    /// the overlay its markers. Runs on its own task, off Blish HUD's update thread.
    /// <para>
    /// It doesn't watch for the inventory all the time: it's idle (no pictures taken) until <see cref="Scan"/> is called
    /// (the feature turned on, the Inventory Key, the Display hotkey), then looks a few times. Once it finds the window
    /// it tracks it until it's gone, then goes idle again.
    /// </para>
    /// </summary>
    internal sealed class InventoryWatcher
    {
        private static readonly Logger Logger = Logger.GetLogger<InventoryWatcher>();

        private const int Idle = -1;
        // Looks while the inventory is open, and while scanning for it.
        private const int OpenLookMs = 250;
        // Looks while nothing on screen has changed for a while.
        private const int StillLookMs = 500;
        private const int StillLooks = 8;
        // While the game isn't focused, is loading or the data is loading: only the cheap checks, no pictures.
        private const int WaitLookMs = 500;
        // When the game window's own picture can't be had, the screen is copied, with the markers hidden: less often.
        private const int ScreenCopyLookMs = 1000;
        // Looks after a scan is started: two seconds, as the window fades in after the key.
        private const int ScanLooks = 8;
        // Looks in a row without the emblem at its place before the inventory counts as closed (a tooltip over it, say).
        private const int LostLooks = 2;
        // The emblem scores 0.00 with the inventory open and about 0.1 while it fades in; nothing else below 0.3.
        private const double EmblemTolerance = 0.2;
        // Fully drawn: after the Inventory Key closed the window, only this finds it again, so it isn't found fading out.
        private const double DrawnTolerance = 0.03;
        private const double EmblemSizeSpread = 0.15;
        // The character's bags are read again this often while the inventory is open, or sooner once slots stop matching.
        private static readonly TimeSpan CharacterRefreshEvery = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan MismatchRefreshAfter = TimeSpan.FromMinutes(1);
        // Files kept: each look saved is two, the annotated picture and the one as captured.
        private const int MaxScreenshots = 20;
        private static readonly TimeSpan ScreenshotEvery = TimeSpan.FromSeconds(5);
        // A slot's marker stays this long after the last look that found its item, while the slot isn't seen empty and
        // the grid hasn't moved, so one look that misses it (a score just over the tolerance, the hover highlight)
        // doesn't make it blink; longer while the cursor is on it, as the game's highlight stays while it's hovered.
        private static readonly TimeSpan HoldMark = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan HoldHovered = TimeSpan.FromSeconds(10);
        // A look that can't read the grid with the window still where it was keeps the last markers this long.
        private static readonly TimeSpan HoldGrid = TimeSpan.FromSeconds(1);
        // A Deposit All Materials button not found (the window still fading in, or made narrower) is looked for again after this.
        private static readonly TimeSpan DepositRetry = TimeSpan.FromMilliseconds(500);
        // It's checked at its place each look; this loose, as the cursor on it lights it up. Anything else scores 0.4 or more.
        private const double DepositCheckTolerance = 0.3;
        // It stays shown this long after it was last seen, so something passing over it doesn't make the buttons blink.
        private static readonly TimeSpan HoldDeposit = TimeSpan.FromSeconds(1);
        private static readonly List<Mark> NoMarks = new List<Mark>();
        // The grid's pixels count as unchanged if fewer than this share of the samples moved by more than PrintChange.
        private const int PrintStep = 4;
        private const int PrintChange = 16;
        private const double PrintChangedShare = 0.005;

        private readonly WatchOptions _options;
        private readonly CleanupLoader _loader;
        private readonly IconCache _icons;
        private readonly BgraImage _emblem;
        private readonly BgraImage _depositButton;
        private readonly InventoryOverlay _overlay;
        private readonly SlotMatcher _matcher = new SlotMatcher();

        // Woken by Scan; waited on between looks.
        private readonly SemaphoreSlim _wake = new SemaphoreSlim(0, 1);
        // Looks left in the current scan; 0 when not scanning.
        private int _scanLeft;
        // A scan's first look waits until then (UTC ticks): after the Inventory Key closed a shown inventory.
        private long _scanStartTicks;
        // The scan was started with the inventory being tracked (its key pressed to close it, or it went away): nothing
        // is said if it finds nothing.
        private volatile bool _scanFromTracking;
        private volatile bool _tracking;
        // Raised by HideNow: a look already running then mustn't show what it found.
        private int _generation;
        private volatile bool _hideRequested;
        // Set by HideNow until the window is found again or the scan ends: only a fully drawn window counts.
        private bool _strictFind;
        // Tracking was paused (a loading screen, character select): look again when the game's back.
        private bool _resume;
        // Waiting for the API data, which couldn't be loaded: a scan starts when it arrives (DataArrived).
        private volatile bool _waitingForData;
        private bool _refreshAsked;
        private int _lost;

        private InventorySpot _spot;
        // The grid's places, kept while only some of its slots are covered, and told apart from it scrolling or moving.
        private readonly GridTracker _grid = new GridTracker();
        private DateTime _lastGridAt = DateTime.MinValue;
        // The markers last shown, by slot, with when each slot's item was last found.
        private Dictionary<Rectangle, (Mark mark, DateTime found)> _held = new Dictionary<Rectangle, (Mark, DateTime)>();
        private DateTime _lastCharacterRefresh = DateTime.UtcNow;
        private DateTime _lastScreenshot = DateTime.MinValue;

        // The grid's pixels at the last look that read it, and what it was matched with, to skip a look that would find the same.
        private byte[] _lastPrint;
        private CleanupResult _lastPrintResult;
        private List<Candidate> _lastPrintCandidates;
        private bool _lastPrintSteady;
        // The markers last shown, shown again by a look that finds nothing changed.
        private List<Mark> _shownMarks = NoMarks;
        private int _still;

        // The Deposit All Materials button: where it was found, for which window place, and when it was last seen there.
        private Rectangle? _deposit;
        private InventorySpot _depositSpot;
        private DateTime _depositSeenAt = DateTime.MinValue;
        private DateTime _depositTriedAt = DateTime.MinValue;

        // A whole-client picture that part-pictures are copied into while the window is tracked.
        private byte[] _frame;

        // The candidates for the current result and character, with their icons as they load.
        private CleanupResult _candidatesFor;
        private string _candidatesCharacter;
        private List<Candidate> _candidates = new List<Candidate>();
        private readonly Dictionary<int, BgraImage> _iconsByItem = new Dictionary<int, BgraImage>();
        private Task _loadingIcons = Task.CompletedTask;

        public InventoryWatcher(WatchOptions options, CleanupLoader loader, IconCache icons, BgraImage emblem, BgraImage depositButton,
            InventoryOverlay overlay)
        {
            _options = options;
            _loader = loader;
            _icons = icons;
            _emblem = emblem;
            _depositButton = depositButton;
            _overlay = overlay;
        }

        /// <summary>Whether the inventory window is being tracked (found, and not gone since).</summary>
        public bool Tracking => _tracking;

        public void Start() => Task.Run(LoopAsync);

        /// <summary>
        /// Looks for the inventory a few times (for a couple of seconds), starting after <paramref name="delay"/>. A
        /// scan without one cancels a wait still pending. Safe from any thread.
        /// </summary>
        public void Scan(TimeSpan delay = default)
        {
            _scanFromTracking = _tracking;
            _waitingForData = false;
            Interlocked.Exchange(ref _scanStartTicks, (DateTime.UtcNow + delay).Ticks);
            Interlocked.Exchange(ref _scanLeft, ScanLooks);
            Wake();
        }

        /// <summary>The API data was loaded: if a scan gave up waiting for it, look again.</summary>
        public void DataArrived()
        {
            if (_waitingForData) Scan();
        }

        /// <summary>
        /// Hides the markers and the buttons at once, as the Inventory Key pressed while the inventory is shown closes
        /// it, rather than after the looks that find it gone. Then call <see cref="Scan"/>: if the key didn't close it
        /// (typed into chat, say), the scan finds it again. Safe from any thread.
        /// </summary>
        public void HideNow()
        {
            Interlocked.Increment(ref _generation);
            _hideRequested = true;
            _overlay.State = null;
        }

        /// <summary>The character's bags are being read again: no need for the regular re-read for a while.</summary>
        public void CharacterRefreshed() => _lastCharacterRefresh = DateTime.UtcNow;

        private void Wake()
        {
            try { _wake.Release(); }
            catch (SemaphoreFullException) { } // already woken
        }

        private async Task LoopAsync()
        {
            var ct = ModuleLifetime.Token;
            while (!ct.IsCancellationRequested)
            {
                int wait;
                try
                {
                    wait = await LookAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Logger.Warn(ex, "Display in Inventory failed to read the inventory.");
                    StopLooking();
                    wait = Idle;
                }
                try
                {
                    // A scan started meanwhile wakes it early.
                    if (wait == Idle) await _wake.WaitAsync(ct);
                    else await _wake.WaitAsync(wait, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        /// <returns>How long to wait before the next look, in milliseconds, or <see cref="Idle"/> to wait for a scan.</returns>
        private async Task<int> LookAsync(CancellationToken ct)
        {
            // What this look finds is shown only if nothing hid the overlay meanwhile (HideNow).
            int generation = Volatile.Read(ref _generation);
            if (_hideRequested)
            {
                // The Inventory Key pressed with the inventory shown: it's closing. Start afresh; the scan that follows
                // (started with it) takes only a fully drawn window, so the one fading out isn't found again.
                _hideRequested = false;
                _tracking = false;
                _resume = false;
                _lost = 0;
                _strictFind = true;
                Clear();
            }
            // Nothing to show in the inventory (the display and its toggle both off), or no scan running: idle.
            if (!_options.Wanted() || (!_tracking && !_resume && Volatile.Read(ref _scanLeft) <= 0))
            {
                _tracking = false;
                _resume = false;
                _lost = 0;
                Interlocked.Exchange(ref _scanLeft, 0);
                _strictFind = false;
                Clear();
                return Idle;
            }
            // The Inventory Key closed the shown inventory: wait a moment before looking, so the window fading out
            // isn't found again. The wait doesn't use up the scan's looks.
            if (!_tracking)
            {
                long wait = Interlocked.Read(ref _scanStartTicks) - DateTime.UtcNow.Ticks;
                if (wait > 0) return (int)Math.Ceiling(wait / (double)TimeSpan.TicksPerMillisecond);
            }

            var gw2 = GameService.GameIntegration.Gw2Instance;
            var mumble = GameService.Gw2Mumble;
            if (!gw2.IsInGame)
            {
                // A loading screen or character select: nothing's drawn, and when the game's back the inventory is looked for again.
                if (_tracking)
                {
                    _tracking = false;
                    _resume = true;
                }
                Clear();
                return WaitLookMs;
            }
            // Neither the game nor Blish HUD has focus: the inventory can't move or change, so the markers stay where
            // they are and nothing is looked at until it's back. A scan waits too, without counting down.
            if (!gw2.Gw2HasFocus) return WaitLookMs;
            if (_resume)
            {
                _resume = false;
                _scanFromTracking = true;
                Interlocked.Exchange(ref _scanLeft, ScanLooks);
            }
            // The map open (the inventory opens over it) and chat or the inventory's search box being typed in carry on
            // as usual: the window can still be moved and its items changed.

            // The window is followed with Display in Inventory off too, for its toggle button; the markers need the
            // display on and the data. The last session's saved list, with its advice, is used until the API answers (a
            // slot moved since then is identified among the character's other items, and the API's list replaces it
            // once loaded); one saved without advice is waited out.
            CleanupResult result = null;
            if (_options.Enabled())
            {
                result = _loader.Current;
                if (result != null && !result.HasAdvice) result = null;
                if (result == null)
                {
                    if (!_loader.Loading && !_refreshAsked && _loader.CanRead)
                    {
                        _refreshAsked = true;
                        _ = _loader.RefreshAsync();
                    }
                    // No data to show yet (loading, no API key, or the load failed): a scan that gives up looks again
                    // once it's loaded.
                    _waitingForData = true;
                }
                else _refreshAsked = false;
            }

            string name = mumble.PlayerCharacter.Name;
            if (result != null) UpdateCandidates(result, name, ct);

            var window = gw2.Gw2WindowHandle;
            if (!Gw2Window.TryGetClientArea(window, out var client)) return WaitLookMs;
            var area = new Rectangle(client.X, client.Y, client.Width, client.Height);
            var (image, screenCopy) = await CaptureAsync(window, area, PartToCapture(area.Size));
            if (image == null) return WaitLookMs;

            var spot = FindInventory(image, fullSearch: !_tracking && Volatile.Read(ref _scanLeft) % 2 == 0,
                _strictFind ? DrawnTolerance : EmblemTolerance);
            int iconSize = InventorySpot.ExpectedIconSize();
            // The picture made ready for reading the grid, once a look (its buffer is shared).
            SlotReader.Picture picture = null;
            SlotReader.Picture PictureFor(InventorySpot at) =>
                picture ?? (picture = new SlotReader.Picture(image, iconSize, at.EmblemX - at.EmblemSize, at.EmblemY - at.EmblemSize));
            // The emblem didn't match (a tooltip over it, the camera behind the see-through window), but if most of the
            // grid's slots are where they were, the window is too.
            if (spot == null && _tracking && _spot != null && _grid.StillThere(PictureFor(_spot))) spot = _spot;
            if (spot == null) return NotFound();

            if (!_tracking)
            {
                _tracking = true;
                Logger.Debug("Found the inventory window.");
            }
            // Found: a scan started meanwhile (its key pressed to close it) is over; if it closed, losing it starts another.
            Interlocked.Exchange(ref _scanLeft, 0);
            _lost = 0;
            _strictFind = false;
            var now = DateTime.UtcNow;
            UpdateDeposit(image, spot, now);

            if (result == null)
            {
                // Only the buttons: Display in Inventory is off, or there's no data yet.
                ClearMarks();
                Publish(generation, NoMarks, moving: false, now);
                return screenCopy ? ScreenCopyLookMs : StillLookMs;
            }

            // Steady: the cursor is away from the inventory, so it can't be scrolled, dragged or resized. Its window is
            // partly see-through, so the camera turning (light to dark behind it, most of all) changes what's read
            // from it, not where it is: what was read stays unless a look disagrees for a while.
            var lastGrid = _grid.Grid;
            bool steady = lastGrid != null && !CursorNear(lastGrid);
            int lookMs = screenCopy ? ScreenCopyLookMs : OpenLookMs;

            // Nothing changed since the last look that read the grid: what it found stands. Not while another shape
            // waits for more looks to agree, nor when the cursor came or went (that changes what's taken), nor with a
            // row showing below the grid (the window made taller leaves the grid's own pixels as they were).
            List<Candidate> candidates;
            lock (_iconsByItem) candidates = _candidates;
            var print = lastGrid == null ? null : PrintOf(image, lastGrid);
            if (print != null && _lastPrint != null && result == _lastPrintResult && candidates == _lastPrintCandidates
                && Same(print, _lastPrint) && !_grid.Pending && steady == _lastPrintSteady
                && _overlay.State != null && !_overlay.State.Moving && !SlotReader.MoreBelow(PictureFor(spot), lastGrid))
            {
                _lastGridAt = now;
                Publish(generation, _shownMarks, moving: false, now);
                RefreshCharacterIfDue(name, now);
                return screenCopy ? ScreenCopyLookMs : ++_still >= StillLooks ? StillLookMs : OpenLookMs;
            }
            _still = 0;

            // This look's read only says whether the grid changed; which slots are seen comes from checking the kept
            // grid's places (GridTracker), so a tooltip or a menu over some slots hides only theirs.
            var read = SlotReader.Read(PictureFor(spot), spot.X, spot.Y, lastGrid);
            var (grid, moving) = _grid.Settle(PictureFor(spot), read, steady, _overlay.Cursor);
            if (grid == null)
            {
                // The window is still there, but none of its slots can be seen: the game's own window over them, say.
                // The last markers stay a moment; the buttons stay.
                if (now - _lastGridAt > HoldGrid)
                {
                    ClearMarks();
                    Publish(generation, NoMarks, moving: false, now);
                }
                else Publish(generation, _shownMarks, moving: false, now);
                SaveScreenshot(image, spot, null, null, "no slot grid; " + _grid.LastDecision);
                return lookMs;
            }

            // Scrolling (or dragged, or resized): the grid's slots aren't where they were, so markers would be drawn where
            // the slots were. None are shown until two looks agree. Read from the frames, so a slot's hover highlight
            // or an animated icon doesn't count as moving.
            _lastGridAt = now;
            _lastPrint = null;
            if (moving)
            {
                _held.Clear();
                Publish(generation, NoMarks, moving: true, now);
                return OpenLookMs;
            }

            var character = result.Character(name);
            var marks = Hold(_matcher.Match(image, grid, iconSize, character, IconOf, candidates), grid, now);
            Publish(generation, marks, moving: false, now);
            _lastPrint = PrintOf(image, grid);
            _lastPrintResult = result;
            _lastPrintCandidates = candidates;
            _lastPrintSteady = steady;
            Logger.Debug($"Grid: {_grid.LastDecision}; {_matcher.LastScored} icon scores worked out, {marks.Count} marked.");
            SaveScreenshot(image, spot, grid, marks, _matcher.LastLayoutText + "; " + _grid.LastDecision);

            // Slots that don't match what the API says: read the character's bags again (the API updates every few minutes).
            int slots = grid.Rows.Sum(r => r.Count);
            bool stale = _matcher.LastMismatches >= 3 && _matcher.LastMismatches * 3 >= slots && now - _lastCharacterRefresh > MismatchRefreshAfter;
            RefreshCharacterIfDue(name, now, stale);
            return lookMs;
        }

        /// <summary>
        /// Shows what this look found, with the Deposit All Materials button as last seen, unless the overlay was hidden
        /// (<see cref="HideNow"/>) since the look began.
        /// </summary>
        private void Publish(int generation, List<Mark> marks, bool moving, DateTime now)
        {
            if (generation != Volatile.Read(ref _generation)) return;
            _shownMarks = marks;
            _overlay.State = new OverlayState { Marks = marks, Moving = moving, Deposit = DepositShown(now) };
        }

        /// <summary>A look that didn't find the window: tracking ends after a couple, a scan counts down.</summary>
        private int NotFound()
        {
            if (_tracking)
            {
                if (++_lost < LostLooks) return OpenLookMs; // the markers and buttons stay for this look
                _tracking = false;
                _lost = 0;
                Clear();
                // Gone, or moved: looked for everywhere for a moment.
                _scanFromTracking = true;
                Interlocked.Exchange(ref _scanLeft, ScanLooks);
                return OpenLookMs;
            }

            Clear();
            if (Interlocked.Decrement(ref _scanLeft) > 0) return OpenLookMs;
            Interlocked.Exchange(ref _scanLeft, 0);
            _strictFind = false;
            Logger.Debug("Didn't find the inventory window; waiting for the Inventory Key.");
            if (!_scanFromTracking && _options.Enabled() && _options.NotifyNotFound()) _options.NotFound();
            return Idle;
        }

        private void RefreshCharacterIfDue(string name, DateTime now, bool stale = false)
        {
            if (string.IsNullOrEmpty(name) || !stale && now - _lastCharacterRefresh <= CharacterRefreshEvery) return;
            _lastCharacterRefresh = now;
            _ = _loader.RefreshCharacterAsync(name);
        }

        /// <summary>Stops tracking and scanning, and clears the overlay.</summary>
        private void StopLooking()
        {
            _tracking = false;
            _resume = false;
            _lost = 0;
            _strictFind = false;
            Interlocked.Exchange(ref _scanLeft, 0);
            Clear();
        }

        /// <summary>Hides the markers and the buttons, and forgets the grid and the Deposit All Materials button.</summary>
        private void Clear()
        {
            _overlay.State = null;
            ClearMarks();
            _deposit = null;
            _depositSpot = null;
        }

        /// <summary>Forgets the grid and its markers; the overlay keeps what it shows until the next publish.</summary>
        private void ClearMarks()
        {
            _grid.Reset();
            _lastGridAt = DateTime.MinValue;
            _lastPrint = null;
            _still = 0;
            _held.Clear();
            _shownMarks = NoMarks;
        }

        /// <summary>Whether the cursor is over the grid or within a slot of it (the scrollbar, the window's corner): where it would be to scroll, drag or resize the window, or to bring up a tooltip or menu.</summary>
        private bool CursorNear(SlotGridOnScreen grid)
        {
            if (!(_overlay.Cursor is System.Drawing.Point c) || grid.Rows.Count == 0 || grid.ColumnLefts.Count == 0) return true;
            int margin = (int)Math.Ceiling(grid.Pitch) + grid.Frame;
            int left = grid.ColumnLefts[0] - margin, top = grid.Rows[0].Top - margin;
            int right = grid.ColumnLefts[grid.ColumnLefts.Count - 1] + grid.Frame + margin;
            int bottom = grid.Rows[grid.Rows.Count - 1].Top + grid.Frame + margin;
            return c.X >= left && c.X <= right && c.Y >= top && c.Y <= bottom;
        }

        /// <summary>
        /// This look's markers, plus the last look's for slots seen this look that it found nothing in and that aren't
        /// empty, for <see cref="HoldMark"/> after their item was last found, or <see cref="HoldHovered"/> while the cursor
        /// is on them. A slot's place may
        /// shift a pixel between looks, so the last markers are matched to this look's slots by their centres.
        /// </summary>
        private List<Mark> Hold(List<Mark> marks, SlotGridOnScreen grid, DateTime now)
        {
            var held = new Dictionary<Rectangle, (Mark mark, DateTime found)>();
            foreach (var mark in marks) held[mark.Bounds] = (mark, now);

            var cursor = _overlay.Cursor;
            var result = new List<Mark>(marks);
            foreach (var (old, found) in _held.Values)
            {
                var slot = SlotAt(grid, old.Bounds);
                if (slot is var (bounds, empty))
                {
                    if (empty || held.ContainsKey(bounds)) continue;
                    bool hovered = cursor is System.Drawing.Point c && bounds.Contains(c);
                    if (now - found > (hovered ? HoldHovered : HoldMark)) continue;
                    var kept = new Mark { Bounds = bounds, Verdict = old.Verdict, Name = old.Name, Moved = old.Moved, Unsure = old.Unsure };
                    held[bounds] = (kept, found);
                    result.Add(kept);
                }
                // A slot not seen this look is covered by a tooltip or a menu: its marker would be drawn over that.
            }
            _held = held;
            return result;
        }

        /// <summary>The slot of this grid whose centre is within a few pixels of the rectangle's, and whether it looks empty.</summary>
        private static (Rectangle bounds, bool empty)? SlotAt(SlotGridOnScreen grid, Rectangle old)
        {
            int cx = old.X + old.Width / 2, cy = old.Y + old.Height / 2, near = Math.Max(3, grid.Frame / 8);
            for (int r = 0; r < grid.Rows.Count; r++)
            {
                var row = grid.Rows[r];
                if (Math.Abs(row.Top + grid.Frame / 2 - cy) > near) continue;
                for (int c = 0; c < row.Count; c++)
                {
                    if (!row.Seen[c]) continue;
                    var bounds = grid.SlotBounds(r, c);
                    if (Math.Abs(bounds.X + bounds.Width / 2 - cx) <= near) return (bounds, row.Empty[c]);
                }
            }
            return null;
        }

        // ---- The grid's pixels, to skip looks that would find the same ----

        /// <summary>The brightness of every few pixels over the grid's slots; null if the grid isn't wholly in the picture.</summary>
        private static byte[] PrintOf(BgraImage image, SlotGridOnScreen grid)
        {
            if (grid.Rows.Count == 0 || grid.ColumnLefts.Count == 0) return null;
            int left = grid.ColumnLefts[0], top = grid.Rows[0].Top;
            int right = grid.ColumnLefts[grid.ColumnLefts.Count - 1] + grid.Frame, bottom = grid.Rows[grid.Rows.Count - 1].Top + grid.Frame;
            if (left < 0 || top < 0 || right > image.Width || bottom > image.Height) return null;
            int columns = (right - left + PrintStep - 1) / PrintStep, rows = (bottom - top + PrintStep - 1) / PrintStep;
            var print = new byte[columns * rows];
            var p = image.Pixels;
            for (int y = 0; y < rows; y++)
            {
                int i = ((top + y * PrintStep) * image.Width + left) * 4;
                for (int x = 0; x < columns; x++, i += PrintStep * 4)
                    print[y * columns + x] = (byte)((p[i] + p[i + 1] + p[i + 2]) / 3);
            }
            return print;
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int allowed = (int)(a.Length * PrintChangedShare), changed = 0;
            for (int i = 0; i < a.Length; i++)
                if (Math.Abs(a[i] - b[i]) > PrintChange && ++changed > allowed) return false;
            return true;
        }

        // ---- Deposit All Materials ----

        /// <summary>
        /// Follows the Deposit All Materials button, where the Display toggle and Refresh buttons go: checked at its
        /// place each look (it moves with the window's width), looked for in its strip when it isn't there.
        /// </summary>
        private void UpdateDeposit(BgraImage image, InventorySpot spot, DateTime now)
        {
            if (spot != _depositSpot)
            {
                // The window was found somewhere else: the button too.
                _depositSpot = spot;
                _deposit = null;
                _depositTriedAt = DateTime.MinValue;
            }
            if (_deposit is Rectangle d && AtPlace(image, d))
            {
                _depositSeenAt = now;
                return;
            }
            if (now - _depositTriedAt < DepositRetry) return;
            _depositTriedAt = now;
            var match = DepositButton.Find(image, spot, _depositButton);
            if (!(match is IconMatch m)) return;
            var found = new Rectangle(m.X - m.Size / 2, m.Y - m.Size / 2, m.Size, m.Size);
            if (found != _deposit) Logger.Debug($"Found Deposit All Materials at {found}.");
            _deposit = found;
            _depositSeenAt = now;
        }

        /// <summary>Whether the button is still at this place. One too small to check there is taken as there, as it was before checks.</summary>
        private bool AtPlace(BgraImage image, Rectangle deposit)
        {
            if (deposit.Width < 16) return true;
            if (deposit.Right > image.Width || deposit.Bottom > image.Height) return false;
            return IconFinder.ScoreAt(image, _depositButton, deposit.X + deposit.Width / 2, deposit.Y + deposit.Height / 2, deposit.Width,
                slotMask: false) <= DepositCheckTolerance;
        }

        /// <summary>The button's place while it's been seen lately; null if not.</summary>
        private Rectangle? DepositShown(DateTime now) => now - _depositSeenAt <= HoldDeposit ? _deposit : null;

        // ---- Pictures ----

        /// <summary>
        /// The part of the client area to picture: all of it while looking for the window, or right of and below the
        /// emblem while it's tracked (the grid and the deposit button are there). All of it while screenshots are saved.
        /// </summary>
        private Rectangle PartToCapture(Size client)
        {
            var spot = _spot;
            if (!_tracking || spot == null || spot.ClientWidth != client.Width || spot.ClientHeight != client.Height || _options.SaveScreenshots())
                return new Rectangle(Point.Empty, client);
            int left = Math.Max(0, spot.EmblemX - spot.EmblemSize), top = Math.Max(0, spot.EmblemY - spot.EmblemSize);
            return new Rectangle(left, top, client.Width - left, client.Height - top);
        }

        /// <param name="part">The part to picture, in client pixels. The picture returned is always the whole client
        /// area's size; outside a part, it holds what an earlier picture left there.</param>
        private async Task<(BgraImage image, bool screenCopy)> CaptureAsync(IntPtr window, Rectangle area, Rectangle part)
        {
            if (area.Width <= 0 || area.Height <= 0 || part.Width <= 0 || part.Height <= 0) return (null, false);
            var onScreen = new Rectangle(area.X + part.X, area.Y + part.Y, part.Width, part.Height);
            byte[] pixels = null;
            bool screenCopy = false;
            if (WindowCapture.UseWindow) pixels = WindowCapture.FromWindow(window, onScreen);
            if (pixels == null)
            {
                // The screen has the markers on it: hidden for the copy.
                screenCopy = true;
                _overlay.HiddenForCapture = true;
                try
                {
                    await Task.Delay(60); // Blish HUD draws a frame or two without them
                    pixels = WindowCapture.FromScreen(onScreen);
                }
                finally
                {
                    _overlay.HiddenForCapture = false;
                }
            }
            if (pixels == null) return (null, screenCopy);
            if (part.Size == area.Size) return (new BgraImage(area.Width, area.Height, pixels), screenCopy);

            int length = area.Width * area.Height * 4;
            if (_frame == null || _frame.Length != length) _frame = new byte[length];
            for (int row = 0; row < part.Height; row++)
                Buffer.BlockCopy(pixels, row * part.Width * 4, _frame, ((part.Y + row) * area.Width + part.X) * 4, part.Width * 4);
            return (new BgraImage(area.Width, area.Height, _frame), screenCopy);
        }

        /// <summary>
        /// The inventory window's place, from its emblem: where it was last time, or, with <paramref name="fullSearch"/>,
        /// looked for everywhere.
        /// </summary>
        private InventorySpot FindInventory(BgraImage image, bool fullSearch, double tolerance)
        {
            var known = _spot;
            if (known != null && known.ClientWidth == image.Width && known.ClientHeight == image.Height
                && IconFinder.ScoreAt(image, _emblem, known.EmblemX, known.EmblemY, known.EmblemSize, slotMask: false) <= tolerance)
                return known;
            if (!fullSearch) return null;

            int expected = InventorySpot.EmblemSizeFor(InventorySpot.ExpectedIconSize());
            var match = IconFinder.Find(image, _emblem, expected, slotMask: false, sizeSpread: EmblemSizeSpread, goodEnough: 0.03);
            if (match == null || match.Value.Score > tolerance) return null;
            _grid.Reset(); // somewhere else: the last grid says nothing about this one
            return _spot = new InventorySpot
            {
                EmblemX = match.Value.X, EmblemY = match.Value.Y, EmblemSize = match.Value.Size,
                ClientWidth = image.Width, ClientHeight = image.Height,
            };
        }

        // ---- Candidates and their icons ----

        private BgraImage IconOf(int itemId)
        {
            lock (_iconsByItem) return _iconsByItem.TryGetValue(itemId, out var icon) ? icon : null;
        }

        /// <summary>
        /// The items the slots may hold: the character's own, then the shared slots' and the bank's (things often move
        /// between them). Their icons load in the background; each is a candidate once its icon is in.
        /// </summary>
        private void UpdateCandidates(CleanupResult result, string character, CancellationToken ct)
        {
            if (result == _candidatesFor && character == _candidatesCharacter) return;
            _candidatesFor = result;
            _candidatesCharacter = character;

            var order = new List<Slot>();
            var own = result.Character(character);
            if (own != null) order.AddRange(own.Slots);
            order.AddRange(result.Account.Places.Where(p => p.Kind == PlaceKind.SharedSlots || p.Kind == PlaceKind.Bank).SelectMany(p => p.Slots));
            var wanted = order.Where(s => !s.IsEmpty && s.Verdict != null).GroupBy(s => s.ItemId).Select(g => g.First()).ToList();

            var candidates = new List<Candidate>();
            foreach (var slot in wanted)
            {
                var item = result.Item(slot.ItemId);
                if (item == null) continue;
                candidates.Add(new Candidate { ItemId = item.Id, AssetId = item.AssetId, Name = item.Name, Verdict = slot.Verdict });
            }

            List<Candidate> ready;
            lock (_iconsByItem)
                ready = candidates.Where(c => _iconsByItem.ContainsKey(c.ItemId)).ToList();
            foreach (var candidate in ready) Fill(candidate);
            lock (_iconsByItem) _candidates = ready;

            // The rest, as their icons load.
            var toLoad = candidates.Where(c => c.Icon == null).ToList();
            _loadingIcons = _loadingIcons.ContinueWith(_ => LoadIconsAsync(result, toLoad, ct), ct,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }

        private void Fill(Candidate candidate)
        {
            lock (_iconsByItem) candidate.Icon = _iconsByItem[candidate.ItemId];
            candidate.Signature = candidate.Signature ?? SlotMatcher.SignatureOfIcon(candidate.Icon);
        }

        private async Task LoadIconsAsync(CleanupResult result, List<Candidate> toLoad, CancellationToken ct)
        {
            foreach (var candidate in toLoad)
            {
                if (ct.IsCancellationRequested || result != _candidatesFor) return;
                var item = result.Item(candidate.ItemId);
                if (item == null || item.AssetId == 0) continue;
                try
                {
                    var (icon, _) = await _icons.GetAsync(item.AssetId, item.Icon, ct);
                    lock (_iconsByItem) _iconsByItem[candidate.ItemId] = icon;
                    Fill(candidate);
                    lock (_iconsByItem)
                        if (result == _candidatesFor) _candidates = new List<Candidate>(_candidates) { candidate };
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex, $"Couldn't get the icon of {item.Name}.");
                }
            }
        }

        // ---- Save Inventory Screenshots ----

        /// <summary>
        /// For tuning the slot reading: the picture with the slots found framed (red: empty, green: marked, grey: not
        /// marked), and what was found written at the top, and the picture as captured. Saved in the background, at most
        /// every few seconds.
        /// </summary>
        private void SaveScreenshot(BgraImage image, InventorySpot spot, SlotGridOnScreen grid, List<Mark> marks, string what)
        {
            if (!_options.SaveScreenshots() || DateTime.UtcNow - _lastScreenshot < ScreenshotEvery) return;
            _lastScreenshot = DateTime.UtcNow;
            string directory = _options.ScreenshotDirectory;
            image = new BgraImage(image.Width, image.Height, (byte[])image.Pixels.Clone()); // the picture's buffer may be reused
            var markSet = new HashSet<Rectangle>(marks?.Select(m => m.Bounds) ?? Enumerable.Empty<Rectangle>());
            _ = Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(directory);
                    using (var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb))
                    {
                        var data = bitmap.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                        for (int y = 0; y < image.Height; y++)
                            Marshal.Copy(image.Pixels, y * image.Width * 4, data.Scan0 + y * data.Stride, image.Width * 4);
                        bitmap.UnlockBits(data);
                        // The picture as captured too, so the reading can be tried again on it without the frames drawn here.
                        string stamp = $"{DateTime.Now:yyyy-MM-dd HH-mm-ss}";
                        bitmap.Save(Path.Combine(directory, $"{stamp} inventory raw.png"), ImageFormat.Png);
                        using (var graphics = Graphics.FromImage(bitmap))
                        using (var font = new Font("Arial", 14))
                        {
                            graphics.DrawRectangle(Pens.Yellow, spot.EmblemX - spot.EmblemSize / 2, spot.EmblemY - spot.EmblemSize / 2, spot.EmblemSize, spot.EmblemSize);
                            string text = $"{what}; slot {spot.Slot} px, first slot at {spot.X},{spot.Y}";
                            if (grid != null)
                            {
                                text += $"; frame {grid.Frame} px, pitch {grid.Pitch:F2} px, {grid.Rows.Count} rows, {grid.Columns} columns, {markSet.Count} marked";
                                for (int r = 0; r < grid.Rows.Count; r++)
                                    for (int c = 0; c < grid.Rows[r].Count; c++)
                                    {
                                        var bounds = grid.SlotBounds(r, c);
                                        var pen = !grid.Rows[r].Seen[c] ? Pens.Yellow : grid.Rows[r].Empty[c] ? Pens.Red : markSet.Contains(bounds) ? Pens.Lime : Pens.Gray;
                                        graphics.DrawRectangle(pen, bounds);
                                    }
                            }
                            graphics.FillRectangle(Brushes.Black, 0, 0, image.Width, 24);
                            graphics.DrawString(text, font, Brushes.White, 4, 2);
                        }
                        bitmap.Save(Path.Combine(directory, $"{stamp} inventory.png"), ImageFormat.Png);
                    }
                    foreach (var old in new DirectoryInfo(directory).GetFiles("*.png").OrderByDescending(f => f.Name).Skip(MaxScreenshots))
                        old.Delete();
                }
                catch (Exception ex)
                {
                    Logger.Warn(ex, "Couldn't save the inventory screenshot.");
                    Blocked.Check(ex, directory);
                }
            });
        }
    }
}
