using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blish_HUD;
using Bytex.InventoryCleanup.Advice;
using Bytex.InventoryCleanup.Data;
using Bytex.ModuleShared;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>What the watcher reads, read again on every look.</summary>
    internal sealed class WatchOptions
    {
        /// <summary>The overlays whose markers are on (allowed and toggled on): only their windows' grids are read.</summary>
        public Func<Overlays> Shown;
        /// <summary>The windows with anything to show (markers or the toggle button): the others aren't looked for.</summary>
        public Func<WindowKinds> Wanted;
        public Func<bool> SaveScreenshots;
        public string ScreenshotDirectory;
        /// <summary>Log Overlay Details: each look's findings and timing are written to Blish HUD's log.</summary>
        public Func<bool> LogDetails;
        /// <summary>The advice not marked by a window showing these overlays: those items aren't looked for.</summary>
        public Func<Overlays, AdviceSet> Hidden;
        /// <summary>The overlays whose player asked to be told when their window isn't found.</summary>
        public Func<Overlays> NotifyNotFound;
        /// <summary>Called (off the update thread) with the windows a look found nothing of, whose player asked to be told.</summary>
        public Action<WindowKinds> NotFound;
    }

    /// <summary>
    /// Looks at the game while a window with item slots is open: the Inventory, the Account Vault or a crafting station
    /// (<see cref="WindowKind"/>), each found by its emblem (as Instant Inventory Items finds the inventory), and the button the
    /// overlay's buttons go by (the inventory's Deposit All Materials, the vault's cog). While Display in Inventory is on,
    /// it reads each window's slot grids (the vault has two: the character's bags and the bank or material storage),
    /// works out which item is in each visible slot (predicted from the API, checked against the icons) and gives the
    /// overlay its markers. Runs on its own task, off Blish HUD's update thread.
    /// <para>
    /// It doesn't watch for the windows all the time: it's idle (no pictures taken) until <see cref="Scan"/> is called
    /// (the feature turned on, the Inventory Key, the Interact Key, the Display hotkey), then looks a few times for the
    /// windows asked for. Each window found is tracked until it's gone; several can be open at once.
    /// </para>
    /// </summary>
    internal sealed class InventoryWatcher
    {
        private static readonly Logger Logger = Logger.GetLogger<InventoryWatcher>();

        private const int Idle = -1;
        // Looks while a window is open, and while scanning for one.
        private const int OpenLookMs = 250;
        // Looks while nothing on screen has changed for a while.
        private const int StillLookMs = 500;
        private const int StillLooks = 8;
        // The least wait between looks, whatever a look took, so the watcher never takes a whole core.
        private const int MinLookGapMs = 30;
        // After the cursor moves onto another slot, the first look waits this long (the tooltip isn't drawn at once:
        // a look 60 ms after found nothing changed), then looks follow each other with no more than MinLookGapMs
        // between them until QuickLooksMs after it.
        private const int TooltipDrawnMs = 60;
        private const int QuickLooksMs = 700;
        // While the game isn't focused, is loading or the data is loading: only the cheap checks, no pictures.
        private const int WaitLookMs = 500;
        // When the game window's own picture can't be had, the screen is copied, with the markers hidden: less often.
        private const int ScreenCopyLookMs = 1000;
        // Before a screen copy, with the markers hidden: Blish HUD draws a frame or two without them.
        private const int ScreenCopySettleMs = 60;
        // Looks after a scan is started: two seconds, as the window fades in after the key.
        private const int ScanLooks = 8;
        // For this long after a scan starts, a window not found yet is looked for this often, and those looks don't count
        // towards ScanLooks: the window fades in over a few frames, and found sooner its markers show sooner. These looks
        // only check the window's last place (cheap); the whole screen is searched only if it has none yet.
        private static readonly TimeSpan FastScanFor = TimeSpan.FromMilliseconds(700);
        private const int FastLookMs = 60;
        // Looks in a row without the emblem at its place before the window counts as closed (a tooltip over it, say).
        private const int LostLooks = 2;
        // Looks in a row that fail (an exception) before the watcher stops and waits for the next scan.
        private const int MaxFailuresInARow = 3;
        // The account is read again early once at least this many visible slots, and this share of them, don't match.
        private const int MinMismatches = 3;
        private const double MismatchShare = 1 / 3.0;
        // An emblem scores 0.00 with its window open and about 0.1 while it fades in; nothing else below 0.3.
        private const double EmblemTolerance = 0.2;
        // Fully drawn: after the Inventory Key closed the window, only this finds it again, so it isn't found fading out.
        private const double DrawnTolerance = 0.03;
        private const double EmblemSizeSpread = 0.15;
        // A full search stops at the first spot scoring this well: only the window fully drawn does.
        private const double EmblemSearchGoodEnough = DrawnTolerance;
        // The character's bags (and the bank and material storage, while the vault is open) are read again this often
        // while shown, or sooner once slots stop matching.
        private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(2);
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
        // A slot that was under a tooltip gets its marker back only after this, while the cursor is on the grid: moving
        // between items, the game hides one tooltip a moment before drawing the next (see HoldBack).
        private static readonly TimeSpan RevealAfter = TimeSpan.FromMilliseconds(450);
        // A look that can't read a grid with the window still where it was keeps its last markers this long.
        private static readonly TimeSpan HoldGrid = TimeSpan.FromSeconds(1);
        // A list row's marker is held only while its icon still scores this well against the item at its place.
        private const double HoldTolerance = 0.12;
        // A button not found (the window still fading in, or made narrower) is looked for again after this.
        private static readonly TimeSpan ButtonRetry = TimeSpan.FromMilliseconds(500);
        // The Deposit All Materials button and the vault's cog are checked at their place each look; this loose, as the
        // cursor on them lights them up. Anything else scores 0.4 or more against the button, 0.37 against the cog.
        private const double ButtonCheckTolerance = 0.3;
        // The cog scores 0.00 where it is.
        private const double CogTolerance = 0.15;
        // A button stays shown this long after it was last seen, so something passing over it doesn't make the overlay's
        // buttons blink.
        private static readonly TimeSpan HoldButton = TimeSpan.FromSeconds(1);
        private static readonly List<Mark> NoMarks = new List<Mark>();
        // A grid's pixels count as unchanged if fewer than this share of the samples moved by more than PrintChange.
        private const int PrintStep = 4;
        private const int PrintChange = 16;
        private const double PrintChangedShare = 0.005;

        /// <summary>One grid of slots in a window, and what's been found in it.</summary>
        private sealed class Pane
        {
            public readonly PaneSpec Spec;
            public readonly int Index;
            // The grid's places, kept while only some of its slots are covered, and told apart from it scrolling or moving.
            public readonly GridTracker Grid = new GridTracker();
            public readonly SlotMatcher Matcher = new SlotMatcher();
            public DateTime LastGridAt = DateTime.MinValue;
            // The markers last shown, by slot, with when each slot's item was last found and the slot's contrast then
            // (SlotMatcher.SpreadAt; null if not known).
            public Dictionary<Rectangle, (Mark mark, DateTime found, double? spread)> Held = new Dictionary<Rectangle, (Mark, DateTime, double?)>();
            // Slots last seen under a tooltip (their centres), and when: their markers wait RevealAfter before coming back.
            public List<(Point centre, DateTime at)> CoveredAt = new List<(Point, DateTime)>();
            // When the grid was last read and matched (the look's time, as CoveredAt's).
            public DateTime LastReadAt;
            // The grid's pixels at the last look that read it, and what it was matched with, to skip a look that would find the same.
            public byte[] LastPrint;
            public CleanupResult LastPrintResult;
            public List<Candidate> LastPrintCandidates;
            public bool LastPrintSteady;
            public AdviceSet LastPrintHidden;
            // The markers last shown, shown again by a look that finds nothing changed.
            public List<Mark> ShownMarks = NoMarks;
            // Scrolling, dragged or resized: none of its markers are shown.
            public bool Moving;
            // The grid was matched with the account's places since it was last reset: the matcher's place is the one shown.
            public bool Matched;
            public int Still;
            // This look found many slots that don't match what the API says.
            public bool Stale;
            // What the last look made of it, for the log and the screenshots.
            public string Text = "";

            public Pane(PaneSpec spec, int index)
            {
                Spec = spec;
                Index = index;
            }

            /// <summary>Forgets the grid and its markers.</summary>
            public void Reset()
            {
                Grid.Reset();
                LastGridAt = DateTime.MinValue;
                LastPrint = null;
                Still = 0;
                Held.Clear();
                CoveredAt.Clear();
                ShownMarks = NoMarks;
                Moving = false;
                Matched = false;
                Stale = false;
            }
        }

        /// <summary>A window's list (the vendor's Sell tab), and what's been found in it.</summary>
        private sealed class ListPane
        {
            public readonly SlotMatcher Matcher = new SlotMatcher { WideCount = true };
            public ListOnScreen List;
            // The markers last shown, by icon, with when each icon's item was last found.
            public Dictionary<Rectangle, (Mark mark, DateTime found)> Held = new Dictionary<Rectangle, (Mark, DateTime)>();
            // The icon column's pixels at the last look that read it, as a grid pane's.
            public byte[] LastPrint;
            public CleanupResult LastPrintResult;
            public List<Candidate> LastPrintCandidates;
            public bool LastPrintSteady;
            public AdviceSet LastPrintHidden;
            public List<Mark> ShownMarks = NoMarks;
            public int Still;
            public bool Stale;
            public string Text = "";

            public void Reset()
            {
                List = null;
                Held.Clear();
                LastPrint = null;
                ShownMarks = NoMarks;
                Still = 0;
                Stale = false;
            }
        }

        /// <summary>What a window shows on the overlay, as last published.</summary>
        private sealed class Shown
        {
            public List<Mark> Marks;
            /// <summary>Which overlay the window shows now (the vault's by its right grid's tab).</summary>
            public Overlays Overlays;
            public Rectangle? Buttons;
            /// <summary>The window's close button, while it's seen; null for none.</summary>
            public Rectangle? Close;
            public List<Rectangle> Areas;
            public long FoundAt;
        }

        /// <summary>One kind of window: whether it's being looked for or tracked, where it is, and its panes.</summary>
        private sealed class Window
        {
            public readonly WindowSpec Spec;
            public readonly Pane[] Panes;
            /// <summary>Its list, for a window with one; null for the others.</summary>
            public readonly ListPane List;

            // The scan's state, set by Scan from any thread and counted down by the looks; locked with _scanLock.
            // Looks left in the current scan; 0 when not scanning.
            public int ScanLeft;
            // A scan's first look waits until then (UTC ticks): after the Inventory Key closed a shown inventory.
            public long ScanStartTicks;
            // Until then (UTC ticks) a scan looks every FastLookMs (Scan's only, not the watcher's own Rescan).
            public long FastUntilTicks;
            // The scan was started with the window being tracked (its key pressed to close it, or it went away):
            // nothing is said if it finds nothing.
            public bool ScanFromTracking;
            // Raised by each Scan, so a look that began before it doesn't end it.
            public int ScanRequests;

            // Raised by HideNow: a look already running then mustn't show what it found. Locked with _publishLock.
            public int Generation;
            public Shown Shown;
            public volatile bool HideRequested;

            // The watcher's own.
            public volatile bool Tracking;
            // Tracking was paused (a loading screen, character select): look again when the game's back.
            public bool Resume;
            // Set by HideNow until the window is found again or the scan ends: only a fully drawn window counts.
            public bool StrictFind;
            public int Lost;
            // When it was found (UTC ticks): the overlay's buttons go by the window found last.
            public long FoundAt;
            public WindowSpot Spot;

            // The button the overlay's buttons go by: where it was found, for which window place, and when it was last seen there.
            public Rectangle? Button;
            public WindowSpot ButtonSpot;
            public DateTime ButtonSeenAt = DateTime.MinValue;
            public DateTime ButtonTriedAt = DateTime.MinValue;

            // For a window whose close button isn't its button (the inventory's): where it was found, and when last seen or looked for.
            public Rectangle? Close;
            public DateTime CloseSeenAt = DateTime.MinValue;
            public DateTime CloseTriedAt = DateTime.MinValue;

            public Window(WindowSpec spec)
            {
                Spec = spec;
                Panes = spec.Panes.Select((p, i) => new Pane(p, i)).ToArray();
                foreach (var pane in Panes)
                {
                    pane.Matcher.CornerMarks = spec.CornerMarks;
                    pane.Matcher.UsesEquipped = pane.Spec.Kind == PaneKind.Equipment;
                }
                if (spec.List != null) List = new ListPane();
            }
        }

        private readonly WatchOptions _options;
        private readonly CleanupLoader _loader;
        private readonly IconCache _icons;
        private readonly BgraImage _depositButton;
        private readonly BgraImage _cog;
        private readonly BgraImage _close;
        private readonly InventoryOverlay _overlay;
        private readonly Window[] _windows;

        // Woken by Scan; waited on between looks.
        private readonly SemaphoreSlim _wake = new SemaphoreSlim(0, 1);
        private Task _loop = Task.CompletedTask;
        private readonly object _scanLock = new object();
        private readonly object _publishLock = new object();
        // Waiting for the API data, which couldn't be loaded: a scan for these starts when it arrives (DataArrived).
        private volatile bool _waitingForData;
        private WindowKinds _waitingKinds;
        // Set by Prepare: the next look (or wake) starts loading the candidates' icons.
        private volatile bool _prepare;
        private bool _refreshAsked;

        // When the character's bags, and the bank and material storage, were last asked for (UTC ticks): set from the update thread too.
        private long _lastCharacterRefreshTicks = DateTime.UtcNow.Ticks;
        private long _lastVaultRefreshTicks = DateTime.UtcNow.Ticks;
        private DateTime _lastScreenshot = DateTime.MinValue;

        // A whole-client picture that part-pictures are copied into while the windows are tracked.
        private byte[] _frame;

        // The candidates for the current result and character, with their icons as they load.
        private CleanupResult _candidatesFor;
        private string _candidatesCharacter;
        private List<Candidate> _candidates = new List<Candidate>();
        private readonly Dictionary<int, BgraImage> _iconsByItem = new Dictionary<int, BgraImage>();
        private Task _loadingIcons = Task.CompletedTask;

        public InventoryWatcher(WatchOptions options, CleanupLoader loader, IconCache icons, WindowSpec[] windows,
            BgraImage depositButton, BgraImage cog, BgraImage close, InventoryOverlay overlay)
        {
            _options = options;
            _loader = loader;
            _icons = icons;
            _depositButton = depositButton;
            _cog = cog;
            _close = close;
            _overlay = overlay;
            _windows = windows.OrderBy(w => w.Kind).Select(w => new Window(w)).ToArray();
        }

        /// <summary>Whether this window is being tracked (found, and not gone since).</summary>
        public bool IsTracking(WindowKind kind) => _windows[(int)kind].Tracking;

        /// <summary>Whether any of the windows is being tracked.</summary>
        public bool TrackingAny => _windows.Any(w => w.Tracking);

        /// <summary>Starts watching, on a task of its own; it ends when the module unloads.</summary>
        public Task Start() => _loop = Task.Run(LoopAsync);

        /// <summary>
        /// Looks for these windows a few times (for a couple of seconds), starting after <paramref name="delay"/>. A scan
        /// without one cancels a wait still pending. Safe from any thread.
        /// </summary>
        public void Scan(WindowKinds kinds, TimeSpan delay = default)
        {
            lock (_scanLock)
            {
                _waitingForData = false;
                long start = (DateTime.UtcNow + delay).Ticks;
                foreach (var w in _windows)
                {
                    if ((kinds & w.Spec.Flag) == 0) continue;
                    w.ScanFromTracking = w.Tracking;
                    w.ScanStartTicks = start;
                    w.FastUntilTicks = start + FastScanFor.Ticks;
                    w.ScanLeft = ScanLooks;
                    w.ScanRequests++;
                }
            }
            Wake();
        }

        /// <summary>
        /// Ends the window's scan, unless one was asked for since the look began (<paramref name="requests"/> is what its
        /// scan requests were then): that one is the player's latest wish, so it stands.
        /// </summary>
        private void EndScan(Window w, int requests)
        {
            lock (_scanLock)
                if (w.ScanRequests == requests) w.ScanLeft = 0;
        }

        private int ScanLeft(Window w)
        {
            lock (_scanLock) return w.ScanLeft;
        }

        /// <summary>Starts a scan of the watcher's own (the window lost, or the game back from a loading screen).</summary>
        private void Rescan(Window w)
        {
            lock (_scanLock)
            {
                w.ScanFromTracking = true;
                w.FastUntilTicks = 0;
                w.ScanLeft = ScanLooks;
            }
        }

        /// <summary>The API data was loaded: if a scan gave up waiting for it, look again.</summary>
        public void DataArrived()
        {
            Prepare();
            if (_waitingForData) Scan(_waitingKinds == WindowKinds.None ? WindowKinds.All : _waitingKinds);
        }

        /// <summary>
        /// New data or another character: the candidates' icons start loading now, on the watcher's task, so they're in
        /// before the inventory is first opened rather than after. Safe from any thread.
        /// </summary>
        public void Prepare()
        {
            _prepare = true;
            Wake();
        }

        /// <summary>The candidates for the data and character now, their icons loading, if the markers could be shown.</summary>
        private void PrepareCandidates(CancellationToken ct)
        {
            if (_options.Shown() == Overlays.None) return;
            var result = _loader.Current;
            string name = GameService.Gw2Mumble.PlayerCharacter.Name;
            if (result == null || !result.HasAdvice || string.IsNullOrEmpty(name)) return;
            UpdateCandidates(result, name, ct);
        }

        /// <summary>
        /// Hides one window's markers (and the buttons, if they're by it) at once, as the Inventory Key pressed while the
        /// inventory is shown closes it, rather than after the looks that find it gone. Then call <see cref="Scan"/>: if
        /// the key didn't close it (typed into chat, say), the scan finds it again. Safe from any thread.
        /// </summary>
        public void HideNow(WindowKind kind)
        {
            var w = _windows[(int)kind];
            // With Publish's check, so a look that checked before this can't show its markers after it.
            lock (_publishLock)
            {
                w.Generation++;
                w.HideRequested = true;
                w.Shown = null;
                ComposeState();
            }
        }

        /// <summary>The character's bags are being read again: no need for the regular re-read for a while.</summary>
        public void CharacterRefreshed() => Interlocked.Exchange(ref _lastCharacterRefreshTicks, DateTime.UtcNow.Ticks);

        /// <summary>The bank and material storage are being read again (the character's bags with them).</summary>
        public void VaultRefreshed()
        {
            Interlocked.Exchange(ref _lastVaultRefreshTicks, DateTime.UtcNow.Ticks);
            CharacterRefreshed();
        }

        private DateTime LastCharacterRefresh => new DateTime(Interlocked.Read(ref _lastCharacterRefreshTicks), DateTimeKind.Utc);
        private DateTime LastVaultRefresh => new DateTime(Interlocked.Read(ref _lastVaultRefreshTicks), DateTimeKind.Utc);

        // When the next look is wanted after the cursor moved onto another slot (ticks; 0 for at once).
        private long _lookAt;
        // Until when looks follow each other quickly after the cursor moved onto another slot (ticks).
        private long _quickUntil;
        // How long the last picture took to capture, for the log.
        private long _lastCaptureMs;

        /// <summary>A line about one look (what it found, how long it took), logged only while Log Overlay Details is on.</summary>
        private void Detail(string text)
        {
            if (_options.LogDetails?.Invoke() == true) Logger.Info(text);
        }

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
                _frame = null;
            }
        }

        private async Task WatchAsync(CancellationToken ct)
        {
            int failures = 0;
            var clock = new System.Diagnostics.Stopwatch();
            while (!ct.IsCancellationRequested)
            {
                int wait;
                clock.Restart();
                try
                {
                    wait = await LookAsync(ct);
                    failures = 0;
                    // The look's own time counts towards the wait: looks a quarter second apart, not that plus each look.
                    if (wait != Idle)
                    {
                        if (TrackingAny) Detail($"Look took {clock.ElapsedMilliseconds} ms (capture {_lastCaptureMs} ms).");
                        wait = (int)Math.Max(MinLookGapMs, wait - clock.ElapsedMilliseconds);
                        // Just after the cursor moved onto another slot: the game draws the tooltip after a moment of
                        // its own, so looks follow each other until it's surely there.
                        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _quickUntil)) wait = MinLookGapMs;
                    }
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
                    // Woken for the cursor coming onto another slot: the game draws its tooltip a frame or so later,
                    // so the look waits for it rather than finding the old picture.
                    long soon = Interlocked.Exchange(ref _lookAt, 0) - DateTime.UtcNow.Ticks;
                    if (soon > 0) await Task.Delay(TimeSpan.FromTicks(soon), ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        /// <summary>The shorter of two waits, <see cref="Idle"/> being the longest.</summary>
        private static int Sooner(int a, int b) => a == Idle ? b : b == Idle ? a : Math.Min(a, b);

        /// <returns>How long to wait before the next look, in milliseconds, or <see cref="Idle"/> to wait for a scan.</returns>
        private async Task<int> LookAsync(CancellationToken ct)
        {
            // What this look finds for a window is shown only if nothing hid it meanwhile (HideNow), and it ends a scan
            // only if none was asked for meanwhile (Scan).
            var generations = new int[_windows.Length];
            var requests = new int[_windows.Length];
            var scanStarts = new long[_windows.Length];
            lock (_publishLock)
                for (int i = 0; i < _windows.Length; i++) generations[i] = _windows[i].Generation;
            lock (_scanLock)
                for (int i = 0; i < _windows.Length; i++)
                {
                    requests[i] = _windows[i].ScanRequests;
                    scanStarts[i] = _windows[i].ScanStartTicks;
                }
            try
            {
                return await LookAtWindowsAsync(requests, scanStarts, ct);
            }
            finally
            {
                Publish(generations);
            }
        }

        private async Task<int> LookAtWindowsAsync(int[] requests, long[] scanStarts, CancellationToken ct)
        {
            if (_prepare)
            {
                _prepare = false;
                PrepareCandidates(ct);
            }
            foreach (var w in _windows)
                if (w.HideRequested)
                {
                    // The Inventory Key pressed with the inventory shown: it's closing. Start afresh; the scan that
                    // follows (started with it) takes only a fully drawn window, so the one fading out isn't found again.
                    w.HideRequested = false;
                    ResetTracking(w, strictFind: true);
                    Clear(w);
                }
            // The windows tracked or looked for. A scan started by the Inventory Key closing the shown inventory waits a
            // moment, so the window fading out isn't found again; the wait doesn't use up the scan's looks. A window with
            // nothing to show (its overlays not allowed, or off with the toggle button hidden) isn't looked for.
            int wait = Idle;
            var active = new List<Window>();
            long nowTicks = DateTime.UtcNow.Ticks;
            var wanted = _options.Wanted();
            foreach (var w in _windows)
            {
                if ((wanted & w.Spec.Flag) == 0)
                {
                    if (w.Tracking || w.Resume || ScanLeft(w) > 0 || w.Shown != null)
                    {
                        ResetTracking(w, strictFind: false);
                        EndScan(w, requests[(int)w.Spec.Kind]);
                        Clear(w);
                    }
                    continue;
                }
                if (!w.Tracking && !w.Resume && ScanLeft(w) <= 0)
                {
                    Clear(w);
                    continue;
                }
                long until = scanStarts[(int)w.Spec.Kind] - nowTicks;
                if (!w.Tracking && until > 0)
                {
                    wait = Sooner(wait, (int)Math.Ceiling(until / (double)TimeSpan.TicksPerMillisecond));
                    continue;
                }
                active.Add(w);
            }
            if (active.Count == 0) return wait;

            var gw2 = GameService.GameIntegration.Gw2Instance;
            var mumble = GameService.Gw2Mumble;
            if (!gw2.IsInGame)
            {
                // A loading screen or character select: nothing's drawn, and when the game's back the windows are looked for again.
                foreach (var w in active)
                {
                    if (w.Tracking)
                    {
                        w.Tracking = false;
                        w.Resume = true;
                    }
                    Clear(w);
                }
                return WaitLookMs;
            }
            // Neither the game nor Blish HUD has focus: the windows can't move or change, so the markers stay where they
            // are and nothing is looked at until it's back. A scan waits too, without counting down.
            if (!gw2.Gw2HasFocus) return WaitLookMs;
            foreach (var w in active)
                if (w.Resume)
                {
                    w.Resume = false;
                    Rescan(w);
                }
            // The map open (the inventory opens over it) and chat or a search box being typed in carry on as usual: the
            // windows can still be moved and their items changed.

            // The windows are followed with Display in Inventory off too, for its toggle button; the markers need the
            // display on and the data. The last session's saved list, with its advice, is used until the API answers (a
            // slot moved since then is identified among the account's other items, and the API's list replaces it once
            // loaded); one saved without advice is waited out.
            CleanupResult result = null;
            var shownOverlays = _options.Shown();
            if (active.Any(w => (w.Spec.Overlays & shownOverlays) != 0))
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
                    _waitingKinds = active.Where(w => (w.Spec.Overlays & shownOverlays) != 0).Aggregate(WindowKinds.None, (k, w) => k | w.Spec.Flag);
                    _waitingForData = true;
                }
                else _refreshAsked = false;
            }

            string name = mumble.PlayerCharacter.Name;
            if (result != null) UpdateCandidates(result, name, ct);

            var window = gw2.Gw2WindowHandle;
            if (!Gw2Window.TryGetClientArea(window, out var client)) return WaitLookMs;
            var area = new Rectangle(client.X, client.Y, client.Width, client.Height);
            var captureClock = System.Diagnostics.Stopwatch.StartNew();
            var (image, screenCopy) = await CaptureAsync(window, area, PartToCapture(area.Size, active), ct);
            _lastCaptureMs = captureClock.ElapsedMilliseconds;
            if (image == null) return WaitLookMs;
            ct.ThrowIfCancellationRequested();

            var now = DateTime.UtcNow;
            int iconSize = InventorySpot.ExpectedIconSize();
            List<Candidate> candidates;
            lock (_iconsByItem) candidates = _candidates;
            var notFound = WindowKinds.None;
            foreach (var w in active)
            {
                // A window whose overlays are all off gets only its buttons.
                var data = (w.Spec.Overlays & shownOverlays) != 0 ? result : null;
                var (next, ended) = LookAtWindow(w, image, data, name, candidates, iconSize, requests[(int)w.Spec.Kind], now, screenCopy, shownOverlays);
                wait = Sooner(wait, next);
                if (ended) notFound |= w.Spec.Flag;
            }

            if (result != null) RefreshIfDue(name, now);
            SaveScreenshot(image);

            // Every scan the player started ended without finding its window, and none is shown: say so for the windows
            // whose shown overlays ask to be told (the Interact Key looks for the vault, the stations and vendors at once,
            // and only one of them can be open).
            if (notFound != WindowKinds.None && !TrackingAny && _windows.All(w => ScanLeft(w) <= 0))
            {
                var notify = _options.NotifyNotFound() & shownOverlays;
                var told = _windows.Where(w => (notFound & w.Spec.Flag) != 0 && (w.Spec.Overlays & notify) != 0)
                    .Aggregate(WindowKinds.None, (k, w) => k | w.Spec.Flag);
                if (told != WindowKinds.None) _options.NotFound(told);
            }
            return wait;
        }

        /// <summary>One window's look: found or not, its button, and each of its panes.</summary>
        /// <returns>How long to wait for its next look; and whether a scan the player started ended without finding it.</returns>
        private (int wait, bool notFoundEnded) LookAtWindow(Window w, BgraImage image, CleanupResult result, string name,
            List<Candidate> candidates, int iconSize, int requests, DateTime now, bool screenCopy, Overlays shownOverlays)
        {
            // The picture made ready for reading this window's grids, once (its buffer is shared, so windows are read one
            // after another).
            SlotReader.Picture picture = null;
            SlotReader.Picture PictureFor(WindowSpot at) =>
                picture ?? (picture = new SlotReader.Picture(image, iconSize, at.RegionTopLeft.X, at.RegionTopLeft.Y, w.Spec.CornerMarks));

            // Just after a scan started, looks come quickly and check only the window's last place (the whole screen only
            // if it hasn't one yet); then a full search every other look.
            bool fast = !w.Tracking && InFastScan(w, now);
            bool fullSearch = !w.Tracking && (fast ? w.Spot == null : ScanLeft(w) % 2 == 0);
            var spot = FindWindow(w, image, fullSearch, w.StrictFind ? DrawnTolerance : EmblemTolerance);
            // The emblem didn't match (a tooltip over it, the camera behind the see-through window), but if most of a
            // grid's slots are where they were, the window is too.
            if (spot == null && w.Tracking && w.Spot != null && w.Panes.Any(p => p.Grid.StillThere(PictureFor(w.Spot)))) spot = w.Spot;
            if (spot == null) return NotFound(w, requests, fast);

            if (!w.Tracking)
            {
                w.Tracking = true;
                w.FoundAt = now.Ticks;
                long startTicks;
                lock (_scanLock) startTicks = w.ScanStartTicks;
                double after = (now.Ticks - startTicks) / (double)TimeSpan.TicksPerMillisecond;
                Logger.Debug(after >= 0 && after < 10000
                    ? $"Found the {w.Spec.Name} window {after:0} ms after its scan started."
                    : $"Found the {w.Spec.Name} window.");
            }
            // Found: the scan is over (one asked for since this look began stands: the key pressed to close it); if it
            // closed, losing it starts another.
            EndScan(w, requests);
            w.Lost = 0;
            w.StrictFind = false;
            UpdateButton(w, image, spot, now);

            if (result == null)
            {
                // Only the buttons: Display in Inventory is off, or there's no data yet.
                foreach (var pane in w.Panes) pane.Reset();
                w.List?.Reset();
                return (screenCopy ? ScreenCopyLookMs : StillLookMs, false);
            }

            // The advice the window's overlay doesn't mark (the vault's by its tab, as last matched): not looked for.
            var hidden = _options.Hidden(OverlaysShownBy(w) & shownOverlays);
            if (w.List != null) return (LookAtList(w, spot, image, result, name, candidates, now, screenCopy, hidden), false);
            // Another of the window's tabs (the Hero window's Build or Wardrobe, say): no grid to mark, but the window is
            // still followed, so choosing the tab marks it at the next look.
            if (w.Spec.PanesShown?.Invoke(image, spot) == false)
            {
                foreach (var pane in w.Panes)
                {
                    pane.Reset();
                    pane.Text = "another tab";
                }
                return (screenCopy ? ScreenCopyLookMs : OpenLookMs, false);
            }
            int wait = Idle;
            foreach (var pane in w.Panes)
                wait = Sooner(wait, LookAtPane(w, spot, pane, PictureFor(spot), image, result, name, candidates, iconSize, now, screenCopy, hidden));
            return (wait, false);
        }

        /// <summary>One grid's look: read, settled against the last, and matched with the account's items.</summary>
        /// <returns>How long to wait for its next look.</returns>
        private int LookAtPane(Window w, WindowSpot spot, Pane pane, SlotReader.Picture picture, BgraImage image, CleanupResult result,
            string name, List<Candidate> candidates, int iconSize, DateTime now, bool screenCopy, AdviceSet hidden)
        {
            pane.Stale = false;
            // Steady: the cursor is away from the grid, so it can't be scrolled, dragged or resized. The windows are partly
            // see-through, so the camera turning (light to dark behind them, most of all) changes what's read from them,
            // not where they are: what was read stays unless a look disagrees for a while.
            var lastGrid = pane.Grid.Grid;
            bool steady = lastGrid != null && !CursorNear(lastGrid);
            int lookMs = screenCopy ? ScreenCopyLookMs : OpenLookMs;

            // Nothing changed since the last look that read the grid: what it found stands. Not while another shape
            // waits for more looks to agree, nor when the cursor came or went (that changes what's taken), nor with a
            // row showing below the grid (the window made taller leaves the grid's own pixels as they were).
            var print = lastGrid == null ? null : PrintOf(image, lastGrid);
            if (print != null && pane.LastPrint != null && result == pane.LastPrintResult && candidates == pane.LastPrintCandidates
                && Same(print, pane.LastPrint) && !pane.Grid.Pending && steady == pane.LastPrintSteady && !pane.Moving
                && hidden == pane.LastPrintHidden
                // Markers held back after a tooltip (HoldBack) come back only from a look that reads the grid: slots
                // uncovered at the last read are waiting (still covered ones were noted at it).
                && !pane.CoveredAt.Any(e => e.at < pane.LastReadAt)
                && !SlotReader.MoreBelow(image, iconSize, lastGrid))
            {
                pane.LastGridAt = now;
                return screenCopy ? ScreenCopyLookMs : ++pane.Still >= StillLooks ? StillLookMs : OpenLookMs;
            }
            pane.Still = 0;

            // This look's read only says whether the grid changed; which slots are seen comes from checking the kept
            // grid's places (GridTracker), so a tooltip or a menu over some slots hides only theirs.
            var first = spot.First(pane.Spec);
            var read = SlotReader.Read(picture, first.X, first.Y, lastGrid, spot.Slack(pane.Spec), spot.MaxRight(pane.Index), spot.Step(pane.Spec));
            var (grid, moving) = pane.Grid.Settle(picture, read, steady, _overlay.Cursor);
            if (grid == null)
            {
                // The window is still there, but none of the grid's slots can be seen: the game's own window over them,
                // say, or a tab without slots (a crafting station's recipes). The last markers stay a moment.
                string decision = pane.Grid.LastDecision;
                // Not before a grid is taken: that would forget the first read waiting for the next look to agree.
                if (pane.Grid.Grid != null && now - pane.LastGridAt > HoldGrid) pane.Reset();
                pane.Text = "no slot grid; " + decision;
                return lookMs;
            }

            // Scrolling (or dragged, or resized): the grid's slots aren't where they were, so markers would be drawn where
            // the slots were. None of this grid's are shown until two looks agree. Read from the frames, so a slot's
            // hover highlight or an animated icon doesn't count as moving.
            pane.LastGridAt = now;
            pane.LastPrint = null;
            if (moving)
            {
                pane.Held.Clear();
                pane.CoveredAt.Clear();
                pane.ShownMarks = NoMarks;
                pane.Moving = true;
                pane.Text = "moving; " + pane.Grid.LastDecision;
                return OpenLookMs;
            }
            pane.Moving = false;

            pane.Matcher.Hidden = hidden;
            // The Hero window's Equipment tab shows only the bags' gear, packed, in an order of the game's: each slot is
            // identified by its icon, as the vendor's list is; the other grids are predicted from the bags' layout.
            var matched = pane.Spec.Kind == PaneKind.Equipment
                ? pane.Matcher.MatchList(image, FilledSlots(grid), iconSize, PlacesFor(pane.Spec.Kind, result, name), candidates)
                : pane.Matcher.Match(image, grid, iconSize, PlacesFor(pane.Spec.Kind, result, name), IconOf, candidates,
                    pane.Spec.Kind == PaneKind.Character ? result.Account.Places.FirstOrDefault(p => p.Kind == PlaceKind.SharedSlots) : null);
            var marks = Hold(pane, matched, grid, now);
            pane.ShownMarks = marks;
            pane.Matched = true;
            pane.LastPrint = PrintOf(image, grid);
            pane.LastPrintResult = result;
            pane.LastPrintCandidates = candidates;
            pane.LastPrintSteady = steady;
            pane.LastPrintHidden = hidden;
            pane.Text = $"{pane.Matcher.LastLayoutText}; {pane.Grid.LastDecision}; {marks.Count} marked";
            Detail($"{w.Spec.Name}, pane {pane.Index + 1}: {pane.Text}; {pane.Matcher.LastScored} icon scores worked out.");

            // Slots that don't match what the API says: read the account again (the API updates every few minutes).
            int slots = grid.Rows.Sum(r => r.Count);
            pane.Stale = pane.Matcher.LastMismatches >= MinMismatches && pane.Matcher.LastMismatches >= slots * MismatchShare;
            return lookMs;
        }

        /// <summary>
        /// A list's look (the vendor's Sell tab): its rows read down the window, from below the close button (or the
        /// highest it can be) to the client area's bottom, and each row's icon identified among the account's items.
        /// </summary>
        /// <returns>How long to wait for its next look.</returns>
        private int LookAtList(Window w, WindowSpot spot, BgraImage image, CleanupResult result, string name, List<Candidate> candidates,
            DateTime now, bool screenCopy, AdviceSet hidden)
        {
            var pane = w.List;
            pane.Stale = false;
            // Another tab (the vendor's goods), or the close button not found yet: nothing to mark. Without the close
            // button, coins that only look like the Sell tab aren't taken for it either.
            if (!(w.Button is Rectangle close) || w.Spec.ListShown?.Invoke(image, spot) == false)
            {
                pane.Reset();
                pane.Text = w.Button == null ? "no close button" : "another tab";
                return screenCopy ? ScreenCopyLookMs : OpenLookMs;
            }
            var (left, rowHeight, icon, inset) = spot.ListGeometry;
            int top = close.Bottom, bottom = image.Height - 1;
            var lastArea = ListArea(pane.List, top, bottom);
            bool steady = lastArea != null && !(_overlay.Cursor is Point c && lastArea.Value.Contains(c)) && _overlay.Cursor != null;

            // Nothing changed in the icon column since the last look that read it: what it found stands.
            int printLeft = left - 6, printWidth = inset * 2 + icon + 12;
            var print = ListReader.PrintOf(image, printLeft, printWidth, top, bottom, PrintStep);
            if (print != null && pane.LastPrint != null && result == pane.LastPrintResult && candidates == pane.LastPrintCandidates
                && Same(print, pane.LastPrint) && steady == pane.LastPrintSteady && hidden == pane.LastPrintHidden)
                return screenCopy ? ScreenCopyLookMs : ++pane.Still >= StillLooks ? StillLookMs : OpenLookMs;
            pane.Still = 0;

            var list = ListReader.Read(image, left, top, bottom, rowHeight, icon, inset);
            // The rows reach right to just short of the close button's column.
            list.Right = Math.Max(list.Left + rowHeight, close.Left);
            pane.List = list;
            pane.Matcher.Hidden = hidden;
            var marks = pane.Matcher.MatchList(image, list.Icons, icon,
                result.Account.Places.Where(p => p.Kind == PlaceKind.SharedSlots).Prepend(result.Character(name)), candidates, list.Inferred);
            // Of the places between the banded rows, only those with an item are rows.
            list.Inferred.RemoveAll(r => marks.All(m => m.Bounds != r));
            int rows = list.Icons.Count + list.Inferred.Count;
            foreach (var mark in marks)
                mark.HoverBounds = Rectangle.FromLTRB(list.Left, mark.Bounds.Top - inset, list.Right, mark.Bounds.Top - inset + rowHeight);
            marks = HoldList(pane, marks, image, icon, now);
            pane.ShownMarks = marks;
            pane.LastPrint = print;
            pane.LastPrintResult = result;
            pane.LastPrintCandidates = candidates;
            pane.LastPrintSteady = steady;
            pane.LastPrintHidden = hidden;
            pane.Text = $"list edge at {list.Left}, rows {rowHeight} px; {rows} rows, {marks.Count} marked";
            Detail($"{w.Spec.Name}: {pane.Text}; {pane.Matcher.LastScored} icon scores worked out.");
            pane.Stale = pane.Matcher.LastMismatches >= MinMismatches && pane.Matcher.LastMismatches >= rows * MismatchShare;
            return screenCopy ? ScreenCopyLookMs : OpenLookMs;
        }

        /// <summary>The list's rows and a row's room around them, where the cursor would hover, scroll or bring up a tooltip; null before it's read.</summary>
        private static Rectangle? ListArea(ListOnScreen list, int top, int bottom)
        {
            if (list == null || list.Icons.Count == 0) return null;
            int margin = list.RowHeight;
            var rows = list.Icons.Concat(list.Inferred).ToList();
            int first = rows.Min(r => r.Top), last = rows.Max(r => r.Bottom);
            return Rectangle.FromLTRB(list.Left - margin, Math.Max(top, first - margin), Math.Max(list.Left, list.Right) + margin, Math.Min(bottom, last + margin));
        }

        /// <summary>
        /// This look's markers, plus the last look's for rows not read this look (the hovered row is drawn lighter, so it
        /// doesn't read as a row) whose icon is still the same item at the same place, for <see cref="HoldMark"/> after it
        /// was last found, or <see cref="HoldHovered"/> while the cursor is on its row.
        /// </summary>
        private List<Mark> HoldList(ListPane pane, List<Mark> marks, BgraImage image, int iconSize, DateTime now)
        {
            var held = new Dictionary<Rectangle, (Mark mark, DateTime found)>();
            foreach (var mark in marks) held[mark.Bounds] = (mark, now);
            var result = new List<Mark>(marks);
            var cursor = _overlay.Cursor;
            int rowHeight = pane.List?.RowHeight ?? iconSize;
            foreach (var (old, found) in pane.Held.Values)
            {
                var b = old.Bounds;
                if (old.ItemId == 0 || marks.Any(m => Math.Abs(m.Bounds.Y - b.Y) < rowHeight / 2)) continue;
                bool hovered = cursor is Point c && (old.HoverBounds ?? b).Contains(c);
                if (now - found > (hovered ? HoldHovered : HoldMark)) continue;
                var icon = IconOf(old.ItemId);
                int cx = b.X + b.Width / 2, cy = b.Y + b.Height / 2;
                if (icon == null || IconFinder.ScoreAt(image, icon, cx, cy, iconSize, wideCount: true) > HoldTolerance) continue;
                // Under the game's see-through tooltip, which the score can't tell (the row under the cursor never is).
                if (!hovered && IconFinder.ContrastAt(image, icon, cx, cy, iconSize, wideCount: true) < SlotMatcher.DimContrast) continue;
                held[b] = (old, found);
                result.Add(old);
            }
            pane.Held = held;
            return result;
        }

        /// <summary>The places a pane's grid may show: the character's bags (with the shared slots, for the Hero window's
        /// gear), or the bank and the material storage.</summary>
        private static IReadOnlyList<Place> PlacesFor(PaneKind kind, CleanupResult result, string name)
        {
            if (kind == PaneKind.Character || kind == PaneKind.Equipment)
            {
                var character = result.Character(name);
                var places = character == null ? new List<Place>() : new List<Place> { character };
                if (kind == PaneKind.Equipment) places.AddRange(result.Account.Places.Where(p => p.Kind == PlaceKind.SharedSlots));
                return places;
            }
            return result.Account.Places.Where(p => p.Kind == PlaceKind.Bank || p.Kind == PlaceKind.Materials).ToList();
        }

        /// <summary>The grid's seen, filled slots, row by row.</summary>
        private static List<Rectangle> FilledSlots(SlotGridOnScreen grid)
        {
            var slots = new List<Rectangle>();
            for (int r = 0; r < grid.Rows.Count; r++)
            {
                var row = grid.Rows[r];
                for (int c = 0; c < row.Count; c++)
                    if (row.Seen[c] && !row.Empty[c]) slots.Add(grid.SlotBounds(r, c));
            }
            return slots;
        }

        /// <summary>
        /// Puts each window's last findings on the overlay, unless the window was hidden (<see cref="HideNow"/>) since the
        /// look began (<paramref name="generations"/>).
        /// </summary>
        private void Publish(int[] generations)
        {
            if (ModuleLifetime.Ended) return;
            var now = DateTime.UtcNow;
            lock (_publishLock)
            {
                for (int i = 0; i < _windows.Length; i++)
                {
                    var w = _windows[i];
                    if (generations[i] != w.Generation) continue;
                    if (!w.Tracking)
                    {
                        w.Shown = null;
                        continue;
                    }
                    w.Shown = new Shown
                    {
                        Marks = w.Panes.Where(p => !p.Moving).SelectMany(p => p.ShownMarks).Concat(w.List?.ShownMarks ?? NoMarks).ToList(),
                        Overlays = OverlaysShownBy(w),
                        Buttons = ButtonsShown(w, now),
                        Close = CloseOf(w, now),
                        Areas = w.Panes.Select(p => p.Grid.Grid == null ? null : NearArea(p.Grid.Grid))
                            .Append(w.List == null ? null : ListArea(w.List.List, 0, int.MaxValue)).OfType<Rectangle>().ToList(),
                        FoundAt = w.FoundAt,
                    };
                }
                ComposeState();
            }
        }

        /// <summary>
        /// The overlay a window shows now: the Account Vault's and stations' by the tab their right grid shows (the bank
        /// or the material storage, as its layout was matched), both while that isn't known.
        /// </summary>
        private static Overlays OverlaysShownBy(Window w)
        {
            if (w.Spec.Overlays != Overlays.Vault) return w.Spec.Overlays;
            var vault = w.Panes.FirstOrDefault(p => p.Spec.Kind == PaneKind.Vault);
            if (vault == null || !vault.Matched) return Overlays.Vault;
            switch (vault.Matcher.LastPlaceKind)
            {
                case PlaceKind.Bank: return Overlays.Bank;
                case PlaceKind.Materials: return Overlays.MaterialStorage;
                default: return Overlays.Vault;
            }
        }

        /// <summary>The overlay's state from every window's:their markers, and the buttons by the window found last. Called holding the publish lock.</summary>
        private void ComposeState()
        {
            if (ModuleLifetime.Ended) return;
            var shown = _windows.Where(w => w.Shown != null).ToList();
            if (shown.Count == 0)
            {
                _overlay.State = null;
                return;
            }
            var withButtons = shown.Where(w => w.Shown.Buttons != null).OrderByDescending(w => w.Shown.FoundAt).FirstOrDefault();
            _overlay.State = new OverlayState
            {
                MarkGroups = shown.Select(w => (w.Shown.Overlays, w.Shown.Marks)).ToList(),
                Buttons = withButtons?.Shown.Buttons,
                ButtonsFor = withButtons?.Spec.Kind,
                ButtonOverlays = withButtons?.Shown.Overlays ?? Overlays.None,
                OpenOverlays = shown.Aggregate(Overlays.None, (all, w) => all | w.Shown.Overlays),
                GridAreas = shown.SelectMany(w => w.Shown.Areas).ToList(),
                CloseButtons = shown.Where(w => w.Shown.Close != null).Select(w => (w.Spec.Kind, w.Shown.Close.Value)).ToList(),
            };
        }

        /// <summary>A look that didn't find the window: tracking ends after a couple, a scan counts down.</summary>
        /// <returns>How long to wait; and whether a scan the player started ended here.</returns>
        /// <summary>The window's scan started moments ago (by <see cref="Scan"/>): it's looked for quickly.</summary>
        private bool InFastScan(Window w, DateTime now)
        {
            lock (_scanLock) return w.ScanLeft > 0 && now.Ticks < w.FastUntilTicks;
        }

        /// <param name="fast">The look was one of a scan's first, quick ones: the next comes soon and this one isn't counted.</param>
        private (int wait, bool notFoundEnded) NotFound(Window w, int requests, bool fast = false)
        {
            if (w.Tracking)
            {
                if (++w.Lost < LostLooks) return (OpenLookMs, false); // the markers and buttons stay for this look
                ResetTracking(w, strictFind: false);
                Clear(w);
                // Gone, or moved: looked for everywhere for a moment.
                Rescan(w);
                return (OpenLookMs, false);
            }

            Clear(w);
            bool scanOver, fromTracking;
            lock (_scanLock)
            {
                // A scan asked for since this look began starts afresh.
                if (w.ScanRequests != requests) return (OpenLookMs, false);
                if (fast) return (FastLookMs, false);
                scanOver = --w.ScanLeft <= 0;
                if (scanOver) w.ScanLeft = 0;
                fromTracking = w.ScanFromTracking;
            }
            if (!scanOver) return (OpenLookMs, false);
            w.StrictFind = false;
            Logger.Debug($"Didn't find the {w.Spec.Name} window; waiting for its key.");
            return (Idle, !fromTracking);
        }

        /// <summary>
        /// Reads the account again when it's due while its slots are shown (every couple of minutes, or after a minute
        /// once many slots don't match): the bank and material storage with the character's bags while a vault pane is
        /// read, else the character's bags.
        /// </summary>
        private void RefreshIfDue(string name, DateTime now)
        {
            if (ModuleLifetime.Ended) return;
            bool Due(IEnumerable<Pane> panes, DateTime last) =>
                panes.Any() && (now - last > RefreshEvery || panes.Any(p => p.Stale) && now - last > MismatchRefreshAfter);
            var shown = _windows.Where(w => w.Tracking).SelectMany(w => w.Panes).Where(p => p.Grid.Grid != null && !p.Moving).ToList();
            if (Due(shown.Where(p => p.Spec.Kind == PaneKind.Vault), LastVaultRefresh))
            {
                VaultRefreshed();
                _ = _loader.RefreshVaultAsync(name);
            }
            else if (!string.IsNullOrEmpty(name) && DueCharacter())
            {
                CharacterRefreshed();
                _ = _loader.RefreshCharacterAsync(name);
            }

            // The character's bags are shown in the inventory's and the vault's grids, the Hero window's gear and the vendor's list.
            bool DueCharacter()
            {
                var lists = _windows.Where(w => w.Tracking && w.List?.List != null && w.List.List.Icons.Count > 0).Select(w => w.List).ToList();
                bool Bags(Pane p) => p.Spec.Kind == PaneKind.Character || p.Spec.Kind == PaneKind.Equipment;
                bool any = shown.Any(Bags) || lists.Count > 0;
                bool stale = shown.Any(p => Bags(p) && p.Stale) || lists.Any(l => l.Stale);
                var last = LastCharacterRefresh;
                return any && (now - last > RefreshEvery || stale && now - last > MismatchRefreshAfter);
            }
        }

        /// <summary>Not tracking the window, nor waiting to look for it again after a loading screen.</summary>
        /// <param name="strictFind">Only a fully drawn window counts when it's next found (it was just closed).</param>
        private static void ResetTracking(Window w, bool strictFind)
        {
            w.Tracking = false;
            w.Resume = false;
            w.Lost = 0;
            w.StrictFind = strictFind;
        }

        /// <summary>Stops tracking and scanning everything, and clears the overlay.</summary>
        private void StopLooking()
        {
            foreach (var w in _windows)
            {
                ResetTracking(w, strictFind: false);
                lock (_scanLock) w.ScanLeft = 0;
                Clear(w);
            }
            lock (_publishLock)
            {
                foreach (var w in _windows) w.Shown = null;
                ComposeState();
            }
        }

        /// <summary>Forgets the window's grids, markers and button; its markers go at the end of the look.</summary>
        private static void Clear(Window w)
        {
            foreach (var pane in w.Panes) pane.Reset();
            w.List?.Reset();
            w.Button = null;
            w.ButtonSpot = null;
            w.Close = null;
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

        /// <summary>The cursor came over a grid: looked at again at once, as it may scroll, drag or hover there.</summary>
        public void CursorCameNear()
        {
            if (TrackingAny) Wake();
        }

        /// <summary>
        /// The cursor moved onto another slot, or off one: the game's tooltip comes, goes or moves over the slots, so
        /// they're looked at again once it's drawn (<see cref="TooltipDrawnMs"/>), not at the next usual look.
        /// </summary>
        public void HoveredSlotChanged()
        {
            if (!TrackingAny) return;
            var now = DateTime.UtcNow;
            Interlocked.Exchange(ref _lookAt, now.AddMilliseconds(TooltipDrawnMs).Ticks);
            Interlocked.Exchange(ref _quickUntil, now.AddMilliseconds(QuickLooksMs).Ticks);
            Wake();
        }

        /// <summary>
        /// This look's markers, plus the last look's for slots seen this look that it found nothing in and that aren't
        /// empty, for <see cref="HoldMark"/> after their item was last found, or <see cref="HoldHovered"/> while the cursor
        /// is on them. A slot's place may shift a pixel between looks, so the last markers are matched to this look's
        /// slots by their centres.
        /// </summary>
        private List<Mark> Hold(Pane pane, List<Mark> marks, SlotGridOnScreen grid, DateTime now)
        {
            var matcher = pane.Matcher;
            var held = new Dictionary<Rectangle, (Mark mark, DateTime found, double? spread)>();
            foreach (var mark in marks) held[mark.Bounds] = (mark, now, matcher.SpreadAt(mark.Bounds));

            var cursor = _overlay.Cursor;
            var result = new List<Mark>(marks);
            // Slots under a tooltip or a menu this look: unseen, or found dimmed.
            var covered = new List<Point>();
            for (int r = 0; r < grid.Rows.Count; r++)
                for (int c = 0; c < grid.Rows[r].Count; c++)
                    if (!grid.Rows[r].Seen[c]) covered.Add(Centre(grid.SlotBounds(r, c)));
            covered.AddRange(matcher.LastCovered.Select(Centre));
            foreach (var (old, found, spread) in pane.Held.Values)
            {
                var slot = SlotAt(grid, old.Bounds);
                if (slot is var (bounds, empty))
                {
                    if (empty || held.ContainsKey(bounds)) continue;
                    bool hovered = cursor is System.Drawing.Point c && bounds.Contains(c);
                    if (now - found > (hovered ? HoldHovered : HoldMark)) continue;
                    // Under the game's see-through tooltip: its item was found dimmed, or the slot has lost most of its
                    // contrast since (a tooltip over part of it spoils the match). The slot under the cursor never is.
                    if (!hovered && (matcher.LastCovered.Contains(bounds)
                                     || spread is double then && matcher.SpreadAt(bounds) is double spreadNow && spreadNow < then * SlotMatcher.DimContrast))
                    {
                        covered.Add(Centre(bounds));
                        continue;
                    }
                    var kept = new Mark { Bounds = bounds, Verdict = old.Verdict, Name = old.Name, Moved = old.Moved, Unsure = old.Unsure };
                    held[bounds] = (kept, found, spread);
                    result.Add(kept);
                }
                // A slot not seen this look is covered by a tooltip or a menu: its marker would be drawn over that.
            }
            pane.Held = held;
            return HoldBack(pane, result, covered, grid, now);
        }

        /// <summary>
        /// Leaves out the markers of slots that were under a tooltip less than <see cref="RevealAfter"/> ago while the
        /// cursor is still on the grid. Moving from one item to the next, the game hides the old tooltip a moment before
        /// it draws the new one, often over the same slots: a look then saw them uncovered and their markers were
        /// drawn over the new tooltip until the next look. They're still held, so they come back once that's passed.
        /// </summary>
        private List<Mark> HoldBack(Pane pane, List<Mark> marks, List<Point> covered, SlotGridOnScreen grid, DateTime now)
        {
            // The cursor off the grid: no item tooltip can be up.
            if (!CursorNear(grid))
            {
                pane.CoveredAt.Clear();
                return marks;
            }
            pane.CoveredAt.RemoveAll(e => now - e.at > RevealAfter);
            foreach (var centre in covered)
            {
                pane.CoveredAt.RemoveAll(e => Near(e.centre, centre, grid));
                pane.CoveredAt.Add((centre, now));
            }
            pane.LastReadAt = now;
            if (pane.CoveredAt.Count == 0) return marks;
            var cursor = _overlay.Cursor;
            // The hovered slot is never under its own tooltip.
            return marks.Where(m => cursor is Point c && m.Bounds.Contains(c)
                                    || !pane.CoveredAt.Any(e => Near(e.centre, Centre(m.Bounds), grid))).ToList();
        }

        private static Point Centre(Rectangle r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);

        /// <summary>Two slot centres of the same slot, which may shift a few pixels between looks.</summary>
        private static bool Near(Point a, Point b, SlotGridOnScreen grid)
        {
            int near = Math.Max(3, grid.Frame / 4);
            return Math.Abs(a.X - b.X) <= near && Math.Abs(a.Y - b.Y) <= near;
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

        // ---- The button the overlay's buttons go by ----

        /// <summary>
        /// Follows the inventory's Deposit All Materials button, or the vault's cog, where the Display toggle and Refresh
        /// buttons go: checked at its place each look (it moves with the window's width), looked for in its strip when it
        /// isn't there.
        /// </summary>
        private void UpdateButton(Window w, BgraImage image, WindowSpot spot, DateTime now)
        {
            if (spot != w.ButtonSpot)
            {
                // The window was found somewhere else: the button too.
                w.ButtonSpot = spot;
                w.Button = null;
                w.ButtonTriedAt = DateTime.MinValue;
                w.Close = null;
                w.CloseTriedAt = DateTime.MinValue;
            }
            UpdateAnchor(w, image, spot, now);
            if (w.Spec.CloseByDeposit) UpdateClose(w, image, now);
        }

        /// <summary>Whether the cursor is on this button (a pixel or two round it): the game lights a hovered button up, so it may not look like itself.</summary>
        private bool CursorOn(Rectangle? button) =>
            button is Rectangle b && _overlay.Cursor is Point c && Rectangle.Inflate(b, 2, 2).Contains(c);

        private void UpdateAnchor(Window w, BgraImage image, WindowSpot spot, DateTime now)
        {
            var anchor = w.Spec.Buttons;
            var picture = anchor == ButtonAnchor.Deposit ? _depositButton : anchor == ButtonAnchor.Cog ? _cog : _close;
            if (anchor == ButtonAnchor.FixedClose)
            {
                // At its place from the emblem, a pixel or two either way: cheap enough to look every time. Kept while the
                // cursor is on it, lit up, so it's still there to be clicked.
                if (CursorOn(w.Button))
                {
                    w.ButtonSeenAt = now;
                    return;
                }
                w.Button = FindFixedClose(image, spot, _close) is IconMatch f && f.Score <= CogTolerance
                    ? new Rectangle(f.X - f.Size / 2, f.Y - f.Size / 2, f.Size, f.Size) : (Rectangle?)null;
                if (w.Button != null) w.ButtonSeenAt = now;
                return;
            }
            if (w.Button is Rectangle d && (CursorOn(d) || AtPlace(image, d, picture)))
            {
                w.ButtonSeenAt = now;
                return;
            }
            if (now - w.ButtonTriedAt < ButtonRetry) return;
            w.ButtonTriedAt = now;
            IconMatch? match;
            switch (anchor)
            {
                case ButtonAnchor.Deposit:
                    match = DepositButton.Find(image, spot.Inventory, _depositButton);
                    break;
                case ButtonAnchor.Cog:
                    match = FindCog(image, spot.CogStrip, spot.CogSize, _cog) is IconMatch cog && cog.Score <= CogTolerance ? cog : (IconMatch?)null;
                    break;
                default:
                    match = FindClose(image, spot, _close) is IconMatch x && x.Score <= CogTolerance ? x : (IconMatch?)null;
                    break;
            }
            if (!(match is IconMatch m)) return;
            var found = new Rectangle(m.X - m.Size / 2, m.Y - m.Size / 2, m.Size, m.Size);
            if (found != w.Button)
                Logger.Debug($"Found the {w.Spec.Name}'s {(anchor == ButtonAnchor.Deposit ? "Deposit All Materials button" : anchor == ButtonAnchor.Cog ? "cog" : "close button")} at {found}.");
            w.Button = found;
            w.ButtonSeenAt = now;
        }

        // The inventory's close button from its Deposit All Materials button, in that button's sizes (measured at 1080p,
        // Normal interface size, at two window widths: the button 26 px, the close button 20 px, its centre 70 px right
        // of and 44 px above the button's).
        private const double CloseFromDepositRight = 70 / 26.0, CloseFromDepositUp = 44 / 26.0, ClosePerDeposit = 20 / 26.0;

        /// <summary>
        /// Follows the close button of a window whose buttons go by its Deposit All Materials button (the inventory's):
        /// checked at its place each look (kept while the cursor is on it, lit up), else looked for a few pixels round its
        /// place from the deposit button.
        /// </summary>
        private void UpdateClose(Window w, BgraImage image, DateTime now)
        {
            if (w.Close is Rectangle c && (CursorOn(c) || AtPlace(image, c, _close)))
            {
                w.CloseSeenAt = now;
                return;
            }
            if (!(w.Button is Rectangle deposit) || now - w.CloseTriedAt < ButtonRetry) return;
            w.CloseTriedAt = now;
            int s = deposit.Width;
            var at = new Point(deposit.X + s / 2 + (int)Math.Round(s * CloseFromDepositRight), deposit.Y + s / 2 - (int)Math.Round(s * CloseFromDepositUp));
            if (!(FindCloseNear(image, at, (int)Math.Round(s * ClosePerDeposit), _close) is IconMatch m) || m.Score > CogTolerance)
            {
                Logger.Debug($"Didn't find the {w.Spec.Name}'s close button near {at}.");
                return;
            }
            var found = new Rectangle(m.X - m.Size / 2, m.Y - m.Size / 2, m.Size, m.Size);
            if (found != w.Close) Logger.Debug($"Found the {w.Spec.Name}'s close button at {found}.");
            w.Close = found;
            w.CloseSeenAt = now;
        }

        /// <summary>
        /// The best match for the vault's cog in its strip, or null if the strip isn't in the picture. Searched at full
        /// size at every pixel (about 20 ms at 1080p; only while it isn't at its known place), then a size either way at
        /// the best: the strip is wide (the whole search box row), <see cref="IconFinder.Find"/>'s coarse pass, at 14 px,
        /// loses a 20 px cog among the search box's edges, and a pixel off it scores worse than those edges.
        /// </summary>
        internal static IconMatch? FindCog(BgraImage image, Rectangle strip, int size, BgraImage cog)
        {
            if (size < 8 || strip.Width < size || strip.Height < size || strip.Right > image.Width || strip.Bottom > image.Height) return null;
            int half = size / 2;
            double best = double.MaxValue;
            int bestX = 0, bestY = 0, bestSize = size;
            for (int y = strip.Top + half; y <= strip.Bottom - size + half; y++)
                for (int x = strip.Left + half; x <= strip.Right - size + half; x++)
                {
                    double score = IconFinder.ScoreAt(image, cog, x, y, size, slotMask: false);
                    if (score < best)
                    {
                        best = score;
                        bestX = x;
                        bestY = y;
                    }
                }
            if (best == double.MaxValue) return null;
            foreach (int s in new[] { size - 1, size + 1 })
            {
                double score = IconFinder.ScoreAt(image, cog, bestX, bestY, s, slotMask: false);
                if (score < best)
                {
                    best = score;
                    bestSize = s;
                }
            }
            return new IconMatch(bestX, bestY, bestSize, best);
        }

        /// <summary>
        /// The best match for a list window's close button, or null: on the lines it can be on (one for each number of
        /// tabs above the emblem's), across to the client area's edge. Only spots that look like it at a glance (light
        /// at two inner corners, dark where the cross meets) are scored, so the search takes a few milliseconds.
        /// </summary>
        internal static IconMatch? FindClose(BgraImage image, WindowSpot spot, BgraImage close) =>
            FindCloseIn(image, spot.CloseCentreBands(), spot.CloseButtonSize, close);

        /// <summary>The best match for a close button of this size with its centre in one of the bands, or null.</summary>
        internal static IconMatch? FindCloseIn(BgraImage image, IEnumerable<Rectangle> bands, int size, BgraImage close)
        {
            int half = size / 2;
            if (size < IconFinder.MinScoreSize) return null;
            // The corners' and the middle's places from the centre, as measured at 20 px: (-7, -6) and (6, 5) light, the middle dark.
            int cornerA = (int)Math.Round(size * 0.33), cornerB = (int)Math.Round(size * 0.28);
            var p = image.Pixels;
            int Lum(int x, int y)
            {
                int i = (y * image.Width + x) * 4;
                return (p[i] + p[i + 1] + p[i + 2]) / 3;
            }

            IconMatch? best = null;
            foreach (var band in bands)
                for (int y = Math.Max(band.Top, half + 1); y < Math.Min(band.Bottom, image.Height - half - 1); y++)
                    for (int x = Math.Max(band.Left, half + 1); x < Math.Min(band.Right, image.Width - half - 1); x++)
                    {
                        int a = Lum(x - cornerA, y - cornerB), b = Lum(x + cornerB, y + cornerB);
                        if (a < 130 || b < 130) continue;
                        int middle = Math.Min(Lum(x, y), Math.Min(Math.Min(Lum(x - 1, y), Lum(x + 1, y)), Math.Min(Lum(x, y - 1), Lum(x, y + 1))));
                        if (middle > Math.Min(a, b) - 80) continue;
                        double score = IconFinder.ScoreAt(image, close, x, y, size, slotMask: false);
                        if (best == null || score < best.Value.Score) best = new IconMatch(x, y, size, score);
                    }
            if (!(best is IconMatch found)) return null;
            foreach (int s in new[] { size - 1, size + 1 })
            {
                double score = IconFinder.ScoreAt(image, close, found.X, found.Y, s, slotMask: false);
                if (score < found.Score) found = new IconMatch(found.X, found.Y, s, score);
            }
            return found;
        }

        /// <summary>
        /// The best match for the close button of a window that can't be resized, within a few pixels of its place from
        /// the emblem (<see cref="WindowSpot.FixedClose"/>), at its size and a pixel either way; null if it's too small to
        /// score or off the picture.
        /// </summary>
        internal static IconMatch? FindFixedClose(BgraImage image, WindowSpot spot, BgraImage close) =>
            FindCloseNear(image, spot.FixedClose, (int)Math.Round(spot.Icon * CloseButtonPerIcon), close);

        /// <summary>The best match for a close button of about this size centred within a few pixels of <paramref name="at"/>; null if too small or off the picture.</summary>
        internal static IconMatch? FindCloseNear(BgraImage image, Point at, int size, BgraImage close)
        {
            int reach = Math.Max(3, size / 5);
            if (size < IconFinder.MinScoreSize) return null;
            IconMatch? best = null;
            for (int y = at.Y - reach; y <= at.Y + reach; y++)
                for (int x = at.X - reach; x <= at.X + reach; x++)
                {
                    if (x - size < 0 || y - size < 0 || x + size >= image.Width || y + size >= image.Height) continue;
                    double score = IconFinder.ScoreAt(image, close, x, y, size, slotMask: false);
                    if (best == null || score < best.Value.Score) best = new IconMatch(x, y, size, score);
                }
            if (!(best is IconMatch found)) return null;
            foreach (int s in new[] { size - 1, size + 1 })
            {
                double score = IconFinder.ScoreAt(image, close, found.X, found.Y, s, slotMask: false);
                if (score < found.Score) found = new IconMatch(found.X, found.Y, s, score);
            }
            return found;
        }

        // The windows' close button is 20 px where an icon is 50.
        private const double CloseButtonPerIcon = 20 / 50.0;

        /// <summary>Whether the button is still at this place. One too small to check there is taken as there, as it was before checks.</summary>
        private static bool AtPlace(BgraImage image, Rectangle button, BgraImage picture)
        {
            if (button.Width < 16) return true;
            if (button.Right > image.Width || button.Bottom > image.Height) return false;
            return IconFinder.ScoreAt(image, picture, button.X + button.Width / 2, button.Y + button.Height / 2, button.Width,
                slotMask: false) <= ButtonCheckTolerance;
        }

        /// <summary>Where the overlay's buttons go right of, while the window's button has been seen lately; null if not.</summary>
        private static Rectangle? ButtonsShown(Window w, DateTime now)
        {
            if (now - w.ButtonSeenAt > HoldButton || !(w.Button is Rectangle button)) return null;
            switch (w.Spec.Buttons)
            {
                case ButtonAnchor.Cog:
                    return w.ButtonSpot == null ? button : w.ButtonSpot.ButtonsBesideCog(button);
                case ButtonAnchor.Close:
                case ButtonAnchor.FixedClose:
                    // As big as the vault's (its cog's size, a little bigger than the close button), level with it.
                    int size = w.ButtonSpot == null ? button.Width : Math.Max(button.Width, w.ButtonSpot.CogSize);
                    return new Rectangle(button.X + (button.Width - size) / 2, button.Y + (button.Height - size) / 2, size, size);
                default:
                    return button;
            }
        }

        /// <summary>
        /// The window's close button while it's been seen lately: the vendor's and the Hero window's as found, the vault's
        /// and stations' at its place above the cog (the cog's size); null for the inventory, whose buttons go by Deposit
        /// All Materials (its close button is followed on its own: <see cref="CloseOf"/>).
        /// </summary>
        private static Rectangle? CloseShown(Window w, DateTime now)
        {
            if (now - w.ButtonSeenAt > HoldButton || !(w.Button is Rectangle button)) return null;
            switch (w.Spec.Buttons)
            {
                case ButtonAnchor.Cog:
                    return w.ButtonSpot == null ? (Rectangle?)null : w.ButtonSpot.ButtonsBesideCog(button);
                case ButtonAnchor.Close:
                case ButtonAnchor.FixedClose:
                    return button;
                default:
                    return null;
            }
        }

        /// <summary>The window's close button while seen lately: its button's place, or its own (<see cref="WindowSpec.CloseByDeposit"/>).</summary>
        private static Rectangle? CloseOf(Window w, DateTime now)
        {
            if (w.Spec.CloseByDeposit) return w.Close is Rectangle c && now - w.CloseSeenAt <= HoldButton ? c : (Rectangle?)null;
            return CloseShown(w, now);
        }

        // ---- Pictures ----

        /// <summary>
        /// The part of the client area to picture: all of it while looking for a window, or right of and below the
        /// tracked windows' emblems (their grids and buttons are there). All of it while screenshots are saved.
        /// </summary>
        private Rectangle PartToCapture(Size client, List<Window> active)
        {
            int left = int.MaxValue, top = int.MaxValue;
            foreach (var w in active)
            {
                var spot = w.Spot;
                if (!w.Tracking || spot == null || spot.ClientWidth != client.Width || spot.ClientHeight != client.Height || ScreenshotDue)
                    return new Rectangle(Point.Empty, client);
                left = Math.Min(left, spot.RegionTopLeft.X);
                top = Math.Min(top, spot.RegionTopLeft.Y);
            }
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
                    // The buttons stay shown (hiding them made them blink): blanked, so the button searches don't take
                    // one of them for the deposit button or the cog.
                    if (captured) Blank(_frame, area.Size, part, _overlay.ButtonsPlaced);
                }
                finally
                {
                    _overlay.HiddenForCapture = false;
                }
            }
            return (captured ? new BgraImage(area.Width, area.Height, _frame) : null, screenCopy);
        }

        /// <summary>Paints the rectangles (client pixels) black in a whole-client picture, within the part pictured.</summary>
        private static void Blank(byte[] pixels, Size client, Rectangle part, Rectangle[] rectangles)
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
        /// The window's place, from its emblem: where it was last time, or, with <paramref name="fullSearch"/>, looked for
        /// everywhere.
        /// </summary>
        /// <remarks>
        /// A window whose emblem's picture also appears elsewhere (the vendor's coins are a skill's icon too) is taken
        /// only with its close button where it must be, which is then where the overlay's buttons go.
        /// </remarks>
        private WindowSpot FindWindow(Window w, BgraImage image, bool fullSearch, double tolerance)
        {
            var known = w.Spot;
            if (known != null && known.StillAt(image, tolerance)) return known;
            if (!fullSearch) return null;

            var spec = w.Spec;
            bool Accept(IconMatch m)
            {
                if (m.Score > tolerance) return false;
                var at = WindowSpot.At(spec, m, image);
                if (spec.Check != null && !spec.Check(image, at)) return false;
                if (spec.Buttons != ButtonAnchor.Close) return true;
                // Candidates are checked in parallel; the close button of the one returned is found again below.
                return FindClose(image, at, _close) is IconMatch c && c.Score <= CogTolerance;
            }
            // By its title emblem first (the vendor's sack), then the emblem itself, for a window without one or with it covered.
            var match = WindowSpot.SearchByTitle(image, spec, EmblemSizeSpread, tolerance, EmblemSearchGoodEnough, Accept)
                ?? WindowSpot.Search(image, spec, EmblemSizeSpread, goodEnough: EmblemSearchGoodEnough,
                accept: spec.Check == null && spec.Buttons != ButtonAnchor.Close ? null : (Func<IconMatch, bool>)Accept);
            if (match == null || match.Value.Score > tolerance) return null;
            var spot = WindowSpot.At(spec, match.Value, image);
            foreach (var pane in w.Panes) pane.Grid.Reset(); // somewhere else: the last grids say nothing about these
            w.List?.Reset();
            if (spec.Buttons == ButtonAnchor.Close && FindClose(image, spot, _close) is IconMatch b && b.Score <= CogTolerance)
            {
                // Found with it: no need to look for it again.
                w.Button = new Rectangle(b.X - b.Size / 2, b.Y - b.Size / 2, b.Size, b.Size);
                w.ButtonSpot = spot;
                w.ButtonSeenAt = DateTime.UtcNow;
            }
            return w.Spot = spot;
        }

        // ---- Candidates and their icons ----

        private BgraImage IconOf(int itemId)
        {
            lock (_iconsByItem) return _iconsByItem.TryGetValue(itemId, out var icon) ? icon : null;
        }

        /// <summary>
        /// The items the slots may hold: the character's own, then the shared slots', the bank's and the material
        /// storage's (things often move between them). Their icons load in the background; each is a candidate once its
        /// icon is in.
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
            // Materials only where some are stored: the rest are drawn faintly, and never marked.
            order.AddRange(result.Account.Places.Where(p => p.Kind == PlaceKind.Materials).SelectMany(p => p.Slots).Where(s => s.Count > 0));
            var wanted = order.Where(s => !s.IsEmpty && s.Verdict != null).GroupBy(s => s.ItemId).Select(g => g.First()).ToList();

            var candidates = new List<Candidate>();
            foreach (var slot in wanted)
            {
                var item = result.Item(slot.ItemId);
                if (item == null) continue;
                candidates.Add(new Candidate { ItemId = item.Id, AssetId = item.AssetId, Name = item.Name, Verdict = slot.Verdict });
            }
            // The Hero window's Equipment tab also lists the gear worn in the character's other equipment templates
            // (not in its bags, so with no advice of its own): marked as equipped, with the templates it's in.
            var ids = new HashSet<int>(candidates.Select(c => c.ItemId));
            var otherTemplates = (own?.Equipment?.Slots ?? Enumerable.Empty<Slot>())
                .Where(s => !s.IsEmpty && !s.EquippedNow && s.Section?.Title == Section.EquippedGear);
            foreach (var slot in otherTemplates)
            {
                var item = result.Item(slot.ItemId);
                if (item == null || !ids.Add(item.Id)) continue;
                candidates.Add(new Candidate
                {
                    ItemId = item.Id, AssetId = item.AssetId, Name = item.Name, Equipped = true,
                    Verdict = new Verdict(AdviceKind.Equipped, TemplatesText(slot.Tabs)),
                });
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

        /// <summary>"Worn in equipment template 1.", "Worn in equipment templates 1 and 3."</summary>
        private static string TemplatesText(List<int> tabs)
        {
            var list = (tabs ?? new List<int>()).Distinct().OrderBy(t => t).Select(t => t.ToString()).ToList();
            if (list.Count == 0) return "Worn in another equipment template.";
            if (list.Count == 1) return $"Worn in equipment template {list[0]}.";
            return $"Worn in equipment templates {string.Join(", ", list.Take(list.Count - 1))} and {list[list.Count - 1]}.";
        }

        private void Fill(Candidate candidate)
        {
            lock (_iconsByItem) candidate.Icon = _iconsByItem[candidate.ItemId];
            candidate.Signature = candidate.Signature ?? SlotMatcher.SignatureOfIcon(candidate.Icon);
            candidate.CornerSignature = candidate.CornerSignature ?? SlotMatcher.SignatureOfIcon(candidate.Icon, skipCorner: true);
            candidate.WideSignature = candidate.WideSignature ?? SlotMatcher.SignatureOfIcon(candidate.Icon, wideCount: true);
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
        /// For tuning the slot reading: the picture with each tracked window's emblem and slots framed (red: empty, green:
        /// marked, grey: not marked), and what was found written at the top, and the picture as captured. Saved in the
        /// background, at most every few seconds.
        /// </summary>
        private void SaveScreenshot(BgraImage image)
        {
            if (!ScreenshotDue) return;
            var parts = new List<InventoryScreenshot.Part>();
            foreach (var w in _windows)
            {
                if (!w.Tracking || w.Spot == null) continue;
                var spot = w.Spot;
                parts.Add(new InventoryScreenshot.Part
                {
                    Name = w.Spec.Name,
                    Emblem = new Rectangle(spot.EmblemX - spot.EmblemSize / 2, spot.EmblemY - spot.EmblemSize / 2, spot.EmblemSize, spot.EmblemSize),
                    Panes = w.Panes.Select(p => (p.Grid.Grid, new HashSet<Rectangle>(p.ShownMarks.Select(m => m.Bounds)),
                        $"pane {p.Index + 1} at {spot.First(p.Spec).X},{spot.First(p.Spec).Y}: {p.Text}")).ToList(),
                    ListIcons = w.List?.List?.Icons.Concat(w.List.List.Inferred).ToList(),
                    ListMarked = w.List == null ? null : new HashSet<Rectangle>(w.List.ShownMarks.Select(m => m.Bounds)),
                    ListText = w.List?.Text,
                    Button = w.Button,
                });
            }
            if (parts.Count == 0) return;
            _lastScreenshot = DateTime.UtcNow;
            string directory = _options.ScreenshotDirectory;
            image = new BgraImage(image.Width, image.Height, (byte[])image.Pixels.Clone()); // the picture's buffer may be reused
            _ = Task.Run(() => InventoryScreenshot.Save(directory, image, parts, MaxScreenshots));
        }
    }
}
