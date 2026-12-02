using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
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
        // Before a screen copy, with the markers hidden: Blish HUD draws a frame or two without them.
        private const int ScreenCopySettleMs = 60;
        // Looks after a scan is started: two seconds, as the window fades in after the key.
        private const int ScanLooks = 8;
        // Looks in a row without the emblem at its place before the inventory counts as closed (a tooltip over it, say).
        private const int LostLooks = 2;
        // Looks in a row that fail (an exception) before the watcher stops and waits for the next scan.
        private const int MaxFailuresInARow = 3;
        // The character is read again early once at least this many visible slots, and this share of them, don't match.
        private const int MinMismatches = 3;
        private const double MismatchShare = 1 / 3.0;
        // The emblem scores 0.00 with the inventory open and about 0.1 while it fades in; nothing else below 0.3.
        private const double EmblemTolerance = 0.2;
        // Fully drawn: after the Inventory Key closed the window, only this finds it again, so it isn't found fading out.
        private const double DrawnTolerance = 0.03;
        private const double EmblemSizeSpread = 0.15;
        // A full search stops at the first spot scoring this well: only the window fully drawn does.
        private const double EmblemSearchGoodEnough = DrawnTolerance;
        // The character's bags are read again this often while the inventory is open, or sooner once slots stop matching.
        private static readonly TimeSpan CharacterRefreshEvery = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan MismatchRefreshAfter = TimeSpan.FromMinutes(1);
        // Icons loaded at once for the candidates, and added to them this many at a time, or this often.
        private const int IconLoadsAtOnce = 4, IconBatch = 16;
        private static readonly TimeSpan IconBatchEvery = TimeSpan.FromMilliseconds(500);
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
        private Task _loop = Task.CompletedTask;
        // The scan's state, set by Scan from any thread and counted down by the looks.
        private readonly object _scanLock = new object();
        // Looks left in the current scan; 0 when not scanning.
        private int _scanLeft;
        // A scan's first look waits until then (UTC ticks): after the Inventory Key closed a shown inventory.
        private long _scanStartTicks;
        // The scan was started with the inventory being tracked (its key pressed to close it, or it went away): nothing
        // is said if it finds nothing.
        private bool _scanFromTracking;
        // Raised by each Scan, so a look that began before it doesn't end it.
        private int _scanRequests;
        private volatile bool _tracking;
        // Raised by HideNow: a look already running then mustn't show what it found. Locked with the overlay's state.
        private readonly object _publishLock = new object();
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
        // When the character's bags were last asked for (UTC ticks): set from the update thread too.
        private long _lastCharacterRefreshTicks = DateTime.UtcNow.Ticks;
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

        /// <summary>Starts watching, on a task of its own; it ends when the module unloads.</summary>
        public Task Start() => _loop = Task.Run(LoopAsync);

        /// <summary>
        /// Looks for the inventory a few times (for a couple of seconds), starting after <paramref name="delay"/>. A
        /// scan without one cancels a wait still pending. Safe from any thread.
        /// </summary>
        public void Scan(TimeSpan delay = default)
        {
            lock (_scanLock)
            {
                _scanFromTracking = _tracking;
                _waitingForData = false;
                _scanStartTicks = (DateTime.UtcNow + delay).Ticks;
                _scanLeft = ScanLooks;
                _scanRequests++;
            }
            Wake();
        }

        /// <summary>
        /// Ends the scan, unless one was asked for since the look began (<paramref name="requests"/> is what
        /// <see cref="_scanRequests"/> was then): that one is the player's latest wish, so it stands.
        /// </summary>
        private void EndScan(int requests)
        {
            lock (_scanLock)
                if (_scanRequests == requests) _scanLeft = 0;
        }

        private int ScanLeft
        {
            get { lock (_scanLock) return _scanLeft; }
        }

        /// <summary>Starts a scan of the watcher's own (the window lost, or the game back from a loading screen).</summary>
        private void Rescan()
        {
            lock (_scanLock)
            {
                _scanFromTracking = true;
                _scanLeft = ScanLooks;
            }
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
            // With Publish's check, so a look that checked before this can't show its markers after it.
            lock (_publishLock)
            {
                _generation++;
                _hideRequested = true;
                _overlay.State = null;
            }
        }

        /// <summary>The character's bags are being read again: no need for the regular re-read for a while.</summary>
        public void CharacterRefreshed() => Interlocked.Exchange(ref _lastCharacterRefreshTicks, DateTime.UtcNow.Ticks);

        private DateTime LastCharacterRefresh => new DateTime(Interlocked.Read(ref _lastCharacterRefreshTicks), DateTimeKind.Utc);

        private void Wake()
        {
            try { _wake.Release(); }
            catch (SemaphoreFullException) { } // already woken
        }

        private async Task LoopAsync()
        {
            var ct = ModuleLifetime.Token;
            try
            {
                await WatchAsync(ct);
            }
            finally
            {
                SlotReader.ReleaseBuffers();
                _frame = null;
            }
        }

        private async Task WatchAsync(CancellationToken ct)
        {
            int failures = 0;
            while (!ct.IsCancellationRequested)
            {
                int wait;
                try
                {
                    wait = await LookAsync(ct);
                    failures = 0;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // One odd picture shouldn't end tracking: looked at again a few times before giving up.
                    if (failures++ == 0) Logger.Warn(ex, "Display in Inventory failed to read the inventory.");
                    else Logger.Debug(ex, "Display in Inventory failed to read the inventory again.");
                    if (failures < MaxFailuresInARow) wait = OpenLookMs;
                    else
                    {
                        StopLooking();
                        failures = 0;
                        wait = Idle;
                    }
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
            // What this look finds is shown only if nothing hid the overlay meanwhile (HideNow), and it ends a scan
            // only if none was asked for meanwhile (Scan).
            int generation, requests;
            long scanStart;
            lock (_publishLock) generation = _generation;
            lock (_scanLock)
            {
                requests = _scanRequests;
                scanStart = _scanStartTicks;
            }
            if (_hideRequested)
            {
                // The Inventory Key pressed with the inventory shown: it's closing. Start afresh; the scan that follows
                // (started with it) takes only a fully drawn window, so the one fading out isn't found again.
                _hideRequested = false;
                ResetTracking(strictFind: true);
                Clear();
            }
            // Nothing to show in the inventory (the display and its toggle both off), or no scan running: idle.
            if (!_options.Wanted() || (!_tracking && !_resume && ScanLeft <= 0))
            {
                ResetTracking(strictFind: false);
                EndScan(requests);
                Clear();
                return Idle;
            }
            // The Inventory Key closed the shown inventory: wait a moment before looking, so the window fading out
            // isn't found again. The wait doesn't use up the scan's looks.
            if (!_tracking)
            {
                long wait = scanStart - DateTime.UtcNow.Ticks;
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
                Rescan();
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
            var (image, screenCopy) = await CaptureAsync(window, area, PartToCapture(area.Size), ct);
            if (image == null) return WaitLookMs;

            ct.ThrowIfCancellationRequested();
            var spot = FindInventory(image, fullSearch: !_tracking && ScanLeft % 2 == 0,
                _strictFind ? DrawnTolerance : EmblemTolerance);
            int iconSize = InventorySpot.ExpectedIconSize();
            // The picture made ready for reading the grid, once a look (its buffer is shared).
            SlotReader.Picture picture = null;
            SlotReader.Picture PictureFor(InventorySpot at) =>
                picture ?? (picture = new SlotReader.Picture(image, iconSize, at.EmblemX - at.EmblemSize, at.EmblemY - at.EmblemSize));
            // The emblem didn't match (a tooltip over it, the camera behind the see-through window), but if most of the
            // grid's slots are where they were, the window is too.
            if (spot == null && _tracking && _spot != null && _grid.StillThere(PictureFor(_spot))) spot = _spot;
            if (spot == null) return NotFound(requests);

            if (!_tracking)
            {
                _tracking = true;
                Logger.Debug("Found the inventory window.");
            }
            // Found: the scan is over (one asked for since this look began stands: the key pressed to close it); if it
            // closed, losing it starts another.
            EndScan(requests);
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
                && _overlay.State is OverlayState shown && !shown.Moving && !SlotReader.MoreBelow(image, iconSize, lastGrid))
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
            bool stale = _matcher.LastMismatches >= MinMismatches && _matcher.LastMismatches >= slots * MismatchShare
                         && now - LastCharacterRefresh > MismatchRefreshAfter;
            RefreshCharacterIfDue(name, now, stale);
            return lookMs;
        }

        /// <summary>
        /// Shows what this look found, with the Deposit All Materials button as last seen, unless the overlay was hidden
        /// (<see cref="HideNow"/>) since the look began.
        /// </summary>
        private void Publish(int generation, List<Mark> marks, bool moving, DateTime now)
        {
            if (ModuleLifetime.Ended) return;
            var grid = _grid.Grid;
            lock (_publishLock)
            {
                if (generation != _generation) return;
                _shownMarks = marks;
                _overlay.State = new OverlayState { Marks = marks, Moving = moving, Deposit = DepositShown(now), GridArea = grid == null ? null : NearArea(grid) };
            }
        }

        /// <summary>A look that didn't find the window: tracking ends after a couple, a scan counts down.</summary>
        private int NotFound(int requests)
        {
            if (_tracking)
            {
                if (++_lost < LostLooks) return OpenLookMs; // the markers and buttons stay for this look
                ResetTracking(strictFind: false);
                Clear();
                // Gone, or moved: looked for everywhere for a moment.
                Rescan();
                return OpenLookMs;
            }

            Clear();
            bool scanOver, fromTracking;
            lock (_scanLock)
            {
                // A scan asked for since this look began starts afresh.
                if (_scanRequests != requests) return OpenLookMs;
                scanOver = --_scanLeft <= 0;
                if (scanOver) _scanLeft = 0;
                fromTracking = _scanFromTracking;
            }
            if (!scanOver) return OpenLookMs;
            _strictFind = false;
            Logger.Debug("Didn't find the inventory window; waiting for the Inventory Key.");
            if (!fromTracking && _options.Enabled() && _options.NotifyNotFound()) _options.NotFound();
            return Idle;
        }

        private void RefreshCharacterIfDue(string name, DateTime now, bool stale = false)
        {
            if (string.IsNullOrEmpty(name) || ModuleLifetime.Ended || !stale && now - LastCharacterRefresh <= CharacterRefreshEvery) return;
            CharacterRefreshed();
            _ = _loader.RefreshCharacterAsync(name);
        }

        /// <summary>Not tracking the window, nor waiting to look for it again after a loading screen.</summary>
        /// <param name="strictFind">Only a fully drawn window counts when it's next found (it was just closed).</param>
        private void ResetTracking(bool strictFind)
        {
            _tracking = false;
            _resume = false;
            _lost = 0;
            _strictFind = strictFind;
        }

        /// <summary>Stops tracking and scanning, and clears the overlay.</summary>
        private void StopLooking()
        {
            ResetTracking(strictFind: false);
            lock (_scanLock) _scanLeft = 0;
            Clear();
        }

        /// <summary>Hides the markers and the buttons, and forgets the grid and the Deposit All Materials button.</summary>
        private void Clear()
        {
            if (!ModuleLifetime.Ended) _overlay.State = null;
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
        private bool CursorNear(SlotGridOnScreen grid) =>
            !(_overlay.Cursor is System.Drawing.Point c) || !(NearArea(grid) is Rectangle area) || area.Contains(c);

        /// <summary>The grid with a slot's room around it (the scrollbar, the window's corner); null for an empty grid.</summary>
        private static Rectangle? NearArea(SlotGridOnScreen grid)
        {
            if (grid.Rows.Count == 0 || grid.ColumnLefts.Count == 0) return null;
            int margin = (int)Math.Ceiling(grid.Pitch) + grid.Frame;
            int left = grid.ColumnLefts[0] - margin, top = grid.Rows[0].Top - margin;
            int right = grid.ColumnLefts[grid.ColumnLefts.Count - 1] + grid.Frame + margin;
            int bottom = grid.Rows[grid.Rows.Count - 1].Top + grid.Frame + margin;
            return Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        }

        /// <summary>The cursor came over the grid: looked at again at once, as it may scroll, drag or hover there.</summary>
        public void CursorCameNear()
        {
            if (_tracking) Wake();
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
            if (!_tracking || spot == null || spot.ClientWidth != client.Width || spot.ClientHeight != client.Height || ScreenshotDue)
                return new Rectangle(Point.Empty, client);
            int left = Math.Max(0, spot.EmblemX - spot.EmblemSize), top = Math.Max(0, spot.EmblemY - spot.EmblemSize);
            return new Rectangle(left, top, client.Width - left, client.Height - top);
        }

        /// <param name="part">The part to picture, in client pixels. The picture returned is always the whole client
        /// area's size; outside a part, it holds what an earlier picture left there.</param>
        private async Task<(BgraImage image, bool screenCopy)> CaptureAsync(IntPtr window, Rectangle area, Rectangle part, CancellationToken ct)
        {
            if (area.Width <= 0 || area.Height <= 0 || part.Width <= 0 || part.Height <= 0) return (null, false);
            var onScreen = new Rectangle(area.X + part.X, area.Y + part.Y, part.Width, part.Height);
            // Pictured straight into one reused whole-client buffer: no new array of many megabytes each look.
            int length = area.Width * area.Height * 4;
            if (_frame == null || _frame.Length != length) _frame = new byte[length];
            bool captured = WindowCapture.UseWindow && WindowCapture.FromWindowInto(window, onScreen, _frame, area.Width, part.Location);
            bool screenCopy = false;
            if (!captured)
            {
                // The screen has the markers on it: hidden for the copy.
                screenCopy = true;
                _overlay.HiddenForCapture = true;
                try
                {
                    await Task.Delay(ScreenCopySettleMs, ct); // Blish HUD draws a frame or two without them
                    captured = WindowCapture.FromScreenInto(onScreen, _frame, area.Width, part.Location);
                    // The buttons stay shown (hiding them made them blink): blanked, so the deposit button's search
                    // doesn't take one of them for it.
                    if (captured) Blank(_frame, area.Size, part, _overlay.Buttons);
                }
                finally
                {
                    _overlay.HiddenForCapture = false;
                }
            }
            return (captured ? new BgraImage(area.Width, area.Height, _frame) : null, screenCopy);
        }

        /// <summary>Paints the rectangles (client pixels) black in a whole-client picture, within the part pictured.</summary>
        private static void Blank(byte[] pixels, Size client, Rectangle part, System.Drawing.Rectangle[] rectangles)
        {
            foreach (var r in rectangles)
            {
                var inside = Rectangle.Intersect(r, part);
                for (int y = inside.Top; y < inside.Bottom; y++)
                {
                    int start = (y * client.Width + inside.Left) * 4;
                    Array.Clear(pixels, start, inside.Width * 4);
                    for (int i = start + 3; i < start + inside.Width * 4; i += 4) pixels[i] = 255;
                }
            }
        }

        /// <summary>
        /// The inventory window's place, from its emblem: where it was last time, or, with <paramref name="fullSearch"/>,
        /// looked for everywhere.
        /// </summary>
        private InventorySpot FindInventory(BgraImage image, bool fullSearch, double tolerance)
        {
            var known = _spot;
            if (known != null && known.StillAt(image, _emblem, tolerance)) return known;
            if (!fullSearch) return null;

            var match = InventorySpot.Search(image, _emblem, EmblemSizeSpread, goodEnough: EmblemSearchGoodEnough);
            if (match == null || match.Value.Score > tolerance) return null;
            _grid.Reset(); // somewhere else: the last grid says nothing about this one
            return _spot = InventorySpot.At(match.Value, image);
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

        /// <summary>
        /// Loads the candidates' icons, a few at a time, and adds them to the candidates in batches: each new list makes
        /// the next look identify every slot afresh, so not one for every icon.
        /// </summary>
        private async Task LoadIconsAsync(CleanupResult result, List<Candidate> toLoad, CancellationToken ct)
        {
            var loaded = new List<Candidate>();
            var publishedAt = DateTime.UtcNow;
            void PublishLoaded()
            {
                // Called holding the lock on loaded.
                if (loaded.Count == 0) return;
                lock (_iconsByItem)
                    if (result == _candidatesFor) _candidates = _candidates.Concat(loaded).ToList();
                loaded.Clear();
                publishedAt = DateTime.UtcNow;
            }

            using (var gate = new SemaphoreSlim(IconLoadsAtOnce))
            {
                async Task LoadAsync(Candidate candidate)
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        if (result != _candidatesFor) return;
                        var item = result.Item(candidate.ItemId);
                        if (item == null || item.AssetId == 0) return;
                        try
                        {
                            var (icon, _) = await _icons.GetAsync(item.AssetId, item.Icon, ct);
                            lock (_iconsByItem) _iconsByItem[candidate.ItemId] = icon;
                            Fill(candidate);
                            lock (loaded)
                            {
                                loaded.Add(candidate);
                                if (loaded.Count >= IconBatch || DateTime.UtcNow - publishedAt >= IconBatchEvery) PublishLoaded();
                            }
                        }
                        catch (Exception ex) when (!ct.IsCancellationRequested)
                        {
                            Logger.Debug(ex, $"Couldn't get the icon of {item.Name}.");
                        }
                    }
                    finally
                    {
                        gate.Release();
                    }
                }

                try
                {
                    await Task.WhenAll(toLoad.Select(LoadAsync));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
            }
            lock (loaded) PublishLoaded();
        }

        // ---- Save Inventory Screenshots ----

        /// <summary>A screenshot would be saved at this look: the whole client area is pictured for it.</summary>
        private bool ScreenshotDue => _options.SaveScreenshots() && DateTime.UtcNow - _lastScreenshot >= ScreenshotEvery;

        /// <summary>
        /// For tuning the slot reading: the picture with the slots found framed (red: empty, green: marked, grey: not
        /// marked), and what was found written at the top, and the picture as captured. Saved in the background, at most
        /// every few seconds.
        /// </summary>
        private void SaveScreenshot(BgraImage image, InventorySpot spot, SlotGridOnScreen grid, List<Mark> marks, string what)
        {
            if (!ScreenshotDue) return;
            _lastScreenshot = DateTime.UtcNow;
            string directory = _options.ScreenshotDirectory;
            image = new BgraImage(image.Width, image.Height, (byte[])image.Pixels.Clone()); // the picture's buffer may be reused
            var markSet = new HashSet<Rectangle>(marks?.Select(m => m.Bounds) ?? Enumerable.Empty<Rectangle>());
            _ = Task.Run(() => InventoryScreenshot.Save(directory, image, spot, grid, markSet, what, MaxScreenshots));
        }
    }
}
