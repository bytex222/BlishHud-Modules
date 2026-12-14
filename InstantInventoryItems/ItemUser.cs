using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blish_HUD;
using Blish_HUD.Controls;
using Blish_HUD.Input;
using Bytex.ModuleShared;
using static Bytex.ModuleShared.ChatInput;
using Mouse = Blish_HUD.Controls.Intern.Mouse;
using MouseButton = Blish_HUD.Controls.Intern.MouseButton;

namespace Bytex.InstantInventoryItems
{
    /// <summary>The settings <see cref="ItemUser"/> reads, read again on every use.</summary>
    internal sealed class UseOptions
    {
        public Func<KeyBinding> InventoryKey;
        public Func<bool> CloseInventory;
        public Func<int> WaitForInventoryMs;
        public Func<double> Tolerance;
        public Func<int> KeyDelayMs;
        public Func<int> ScrollWaitMs, NotchGapMs, ScrollAfterMs, HideBarsMs, ClickWaitMs, HoldClickMs, ClickGapMs;
        public Func<bool> SaveScreenshots;
        public string ScreenshotDirectory;
        /// <summary>Hides (true) or shows again (false) the bars, so they're neither in a screen copy nor under the click.</summary>
        public Action<bool> HideBars;
        /// <summary>Whether one of the bars is drawn over this screen position, where it would take the click.</summary>
        public Func<int, int, bool> BarAt;
        public Func<bool> ScrollInventory;
        /// <summary>Whether the inventory's slots are read and each checked for the item, rather than the whole screen searched.</summary>
        public Func<bool> CheckEverySlot;
        /// <summary>Whether the scroll step is worked out from the window's height and how far a notch scrolls.</summary>
        public Func<bool> AutoScrollStep;
        /// <summary>The scroll step while <see cref="AutoScrollStep"/> is off, or the slots can't be read.</summary>
        public Func<int> ScrollNotches;
        /// <summary>The inventory window's emblem (the bag at its top left), to find the window by.</summary>
        public BgraImage InventoryEmblem;
        /// <summary>The middle of the inventory's Deposit All Materials button.</summary>
        public BgraImage DepositButton;
        /// <summary>Whether the player is in PvP or WvW, where Instant Inventory Items does nothing.</summary>
        public Func<bool> InPvp;
    }

    /// <summary>
    /// Uses an item: opens the inventory if the item isn't on screen already, finds the item's icon in a screenshot,
    /// double-clicks it, puts the cursor back and closes the inventory again. One at a time.
    /// </summary>
    internal sealed class ItemUser
    {
        private static readonly Logger Logger = Logger.GetLogger<ItemUser>();

        private const int MaxScreenshots = 10;

        // Scroll steps in one search, up and down together: the most a large inventory needs, and a limit on how far
        // the camera zooms if the wheel somehow misses the inventory.
        private const int MaxScrollSteps = 80;
        // The most notches in one step worked out from the window's height.
        private const int MaxAutoNotches = 20;
        // The search around the slots, for what the slots' reading missed: finer than IconFinder's own, as it covers
        // only the inventory's part of the screen.
        private const int FineCoarseSize = 24, FineCandidates = 24;
        // The emblem scores 0.00 with the inventory open and about 0.1 while it fades in; nothing else scores below 0.3.
        private const double EmblemTolerance = 0.2;
        // The emblem's drawn size may be this share off the size worked out from the interface size.
        private const double EmblemSizeSpread = 0.15;

        // A fully drawn emblem scores 0.00; while the window fades in it scores about 1 at the same place.
        private const double EmblemDrawn = 0.03;
        // A match this close is certainly the item, so the search stops there (real matches score 0.00–0.02).
        private const double GoodEnough = 0.03;
        // The inventory is drawn about 0.45 s after the key; if it isn't at its last place by this time, it's elsewhere.
        private const int LastPlaceGraceMs = 600;
        // Between looks at the game while waiting for something to be drawn: a couple of game frames.
        private const int PollMs = 30;
        // After the cursor is moved away, for the game to draw a few frames without its tooltip.
        private const int TooltipGoneMs = 60;
        // The most looks while waiting for a scroll to finish; the game's smooth scroll takes a few frames.
        private const int MaxSettleLooks = 10;

        private bool _barsHidden;
        // Where the inventory window was last seen this session, checked first as it rarely moves; null if unknown.
        private InventorySpot _inventory;
        // How far one notch scrolls the inventory, in pixels, at this icon size; 0 until it's been measured. The furthest
        // seen this session, as a step that reaches the top or bottom moves less.
        private double _notchPixels;
        private int _notchPixelsIconSize;
        // Whether more than one step agreed on it: a single one may have been cut short by the top or bottom.
        private bool _notchPixelsSure;
        // The lowest whole row's bottom seen in this scroll search: slots are in view at least down to there.
        private int _viewBottom;

        // Screenshots being saved, one after another.
        private readonly object _savingLock = new object();
        private Task _saving = Task.CompletedTask;
        // Where the player had the cursor before this use first moved it; null if it hasn't.
        private (int x, int y)? _playerCursor;
        // What the current use did and when, logged when it ends.
        private System.Text.StringBuilder _steps;
        private readonly Stopwatch _useWatch = new Stopwatch();

        private readonly IconCache _icons;
        private readonly UseOptions _options;
        private readonly CancellationToken _unloading;
        private int _busy;

        /// <summary>The item being used, for the bars to show; null when idle.</summary>
        public BarItem Current { get; private set; }

        public ItemUser(IconCache icons, UseOptions options, CancellationToken unloading)
        {
            _icons = icons;
            _options = options;
            _unloading = unloading;
        }

        /// <summary>Starts using the item unless another is still being used.</summary>
        /// <param name="fromHotkey">Waits for the hotkey's modifiers to be let go, since they'd change the clicks.</param>
        public void Use(BarItem item, bool fromHotkey)
        {
            if (item == null || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
            Current = item;
            // Off Blish HUD's input thread: awaits would resume there, and if Blish HUD restarts that thread the use
            // never finishes and the module stays busy until reload.
            _ = Task.Run(() => UseAsync(item, fromHotkey));
        }

        private async Task UseAsync(BarItem item, bool fromHotkey)
        {
            _barsHidden = false;
            _steps = new System.Text.StringBuilder();
            _useWatch.Restart();
            string outcome = "done";
            try
            {
                EnsureAllowed();
                var gw2 = GameService.GameIntegration.Gw2Instance;
                if (!gw2.IsInGame) throw new AbortException("Only works in game.");
                // The inventory key would be typed into chat instead.
                if (GameService.Gw2Mumble.UI.IsTextInputFocused) throw new AbortException("Close chat first.");

                if (item.Action == BarItem.DepositMaterials)
                {
                    await DepositMaterialsAsync(fromHotkey);
                    return;
                }
                if (item.Action != null) throw new AbortException("This version can't do that.");

                var (icon, iconSource) = await _icons.GetAsync(item.AssetId, item.Icon, _unloading);
                Step($"icon from {iconSource}");
                if (fromHotkey) await ReleaseModifiersAsync();

                await ChatActions.FocusGameAsync();

                await MoveCursorAwayAsync();
                var shot = await CaptureAsync();
                bool opened = false;
                // Pressing the inventory key would close an inventory that's open already, so the window is looked for
                // everywhere unless it's at its last place: the player may have moved it. Its slots are then searched,
                // so the same icon elsewhere on screen (in the bank, say) isn't taken for the item.
                var spot = FindInventory(shot, search: true);
                Search(shot, item, icon, spot);
                if (shot.Found == null && spot == null)
                {
                    await PressInventoryKeyAsync();
                    opened = true;
                    (shot, spot) = await WaitForInventoryAsync(item, icon);
                }

                int scrolled = 0; // wheel notches from where the inventory was: negative up, positive down
                if (shot.Found == null && _options.ScrollInventory())
                {
                    spot = spot ?? FindInventory(shot, search: true);
                    // Not pressing the key again: without the window in sight there's no telling whether the inventory
                    // is open, and the key would toggle it.
                    if (spot == null) throw new AbortException("Couldn't find your inventory window. Check Inventory Key.");
                    (shot, scrolled) = await ScrollSearchAsync(item, icon, shot, spot, fromTop: opened);
                }

                if (shot.Found == null)
                {
                    // Back where the player had it, if they had it open.
                    if (!opened) await ScrollAsync(spot, -scrolled);
                    else if (spot != null && _options.CloseInventory()) await PressInventoryKeyAsync();
                    throw new AbortException(_options.ScrollInventory()
                        ? "Not in your inventory. If it is, raise Match Tolerance."
                        : "Not in view. Turn on Scroll the Inventory, or scroll to it.");
                }

                var (x, y) = shot.Found.Value;
                // The click goes to whatever is on top, so a bar over the item would take it.
                if (_options.BarAt(x, y)) await HideBarsAsync();
                await ClickAsync(x, y, clicks: 2);
                Step("double-clicked");
                if (opened && _options.CloseInventory()) await PressInventoryKeyAsync();
            }
            catch (AbortException ex)
            {
                outcome = ex.Message;
                Notify.Warning("Instant Inventory Items", ex.Message);
            }
            catch (OperationCanceledException) when (_unloading.IsCancellationRequested)
            {
                outcome = "stopped (module unloading)";
            }
            catch (Exception ex)
            {
                outcome = "failed";
                Logger.Warn(ex, $"Using {item.Name} failed.");
                Notify.Warning("Instant Inventory Items", "Something went wrong. See the Blish HUD log.");
            }
            finally
            {
                // Each step with its time, to see where a use spends it. In the log as Info while Save Search
                // Screenshots is on (it's for looking into searches), else only in Blish HUD's debug log.
                RestorePlayerCursor();
                string log = $"Used {item.Name} in {_useWatch.ElapsedMilliseconds} ms: {outcome}\n{_steps}";
                if (_options.SaveScreenshots()) Logger.Info(log.TrimEnd());
                else Logger.Debug(log.TrimEnd());
                _steps = null;
                if (_barsHidden) _options.HideBars(false);
                _barsHidden = false;
                Current = null;
                Interlocked.Exchange(ref _busy, 0);
            }
        }

        /// <summary>
        /// Presses the inventory's Deposit All Materials button: opens the inventory if it isn't open, finds the button
        /// in the row of icons at the window's top right, clicks it, and closes the inventory again if it opened it.
        /// </summary>
        private async Task DepositMaterialsAsync(bool fromHotkey)
        {
            if (fromHotkey) await ReleaseModifiersAsync();
            await ChatActions.FocusGameAsync();

            var shot = await CaptureAsync();
            bool opened = false;
            var spot = FindInventory(shot, search: true);
            if (spot == null)
            {
                await PressInventoryKeyAsync();
                opened = true;
                (shot, spot) = await WaitForInventoryAsync(null, null);
            }
            // Not pressing the key again: without the window in sight there's no telling whether it's open.
            if (spot == null) throw new AbortException("Couldn't find your inventory window. Check Inventory Key.");

            var button = FindDepositButton(shot, spot);
            if (button == null)
            {
                if (opened && _options.CloseInventory()) await PressInventoryKeyAsync();
                throw new AbortException("Couldn't find Deposit All Materials.");
            }

            var (x, y) = button.Value;
            if (_options.BarAt(x, y)) await HideBarsAsync();
            await ClickAsync(x, y, clicks: 1);
            Step("clicked Deposit All Materials");
            if (opened && _options.CloseInventory()) await PressInventoryKeyAsync();
        }

        /// <summary>Where the Deposit All Materials button is (screen pixels), or null (<see cref="DepositButton"/>).</summary>
        private (int x, int y)? FindDepositButton(Snapshot shot, InventorySpot spot)
        {
            var watch = Stopwatch.StartNew();
            var match = DepositButton.Best(shot.Screen, spot, _options.DepositButton);
            bool found = match != null && match.Value.Score <= DepositButton.Tolerance;
            Step($"looked for Deposit All Materials in {watch.ElapsedMilliseconds} ms: best {(match == null ? "none" : $"{match.Value.Score:F3} at {match.Value.X},{match.Value.Y}")} (expected {spot.DepositSize} px), {(found ? "found" : "not found")}");

            if (_options.SaveScreenshots()) SaveScreenshot(shot.Screen, match, BarItem.DepositMaterialsName, found);
            if (!found) return null;
            return (shot.Area.X + match.Value.X, shot.Area.Y + match.Value.Y);
        }

        /// <summary>Stops a use as soon as the player is in PvP or WvW.</summary>
        private void EnsureAllowed()
        {
            if (_options.InPvp()) throw new AbortException("Off in PvP and WvW.");
        }

        /// <summary>A screenshot of the game, and where the item is in it (screen pixels), if it is.</summary>
        private sealed class Snapshot
        {
            public BgraImage Screen;
            /// <summary>The inventory's slots, if <see cref="GridOf"/> has read them; null also if they can't be.</summary>
            public SlotGridOnScreen Grid;
            public bool GridRead;
            public System.Drawing.Rectangle Area;
            public (int x, int y)? Found;
        }

        /// <summary>A screenshot of the game, not searched yet.</summary>
        private async Task<Snapshot> CaptureAsync()
        {
            EnsureAllowed();
            EnsureSafe(chatOpen: false);
            _unloading.ThrowIfCancellationRequested();
            var window = GameService.GameIntegration.Gw2Instance.Gw2WindowHandle;
            if (!ScreenGrab.TryGetClientArea(window, out var area)) throw new AbortException("Couldn't find the game window.");
            var watch = Stopwatch.StartNew();
            var screen = await CaptureScreenAsync(window, area);
            Step($"captured in {watch.ElapsedMilliseconds} ms");
            return new Snapshot { Screen = screen, Area = area };
        }

        /// <summary>
        /// Searches a screenshot for the item, filling in <see cref="Snapshot.Found"/>: every slot of the inventory, or,
        /// if they can't be read, the inventory's part of the screen. That takes several times as long, so with the slots
        /// read it's only done as well when there's no scrolling to find the item by.
        /// </summary>
        /// <param name="spot">Where the inventory is; null if it isn't known, and the whole screen is searched, as it is
        /// while Find Items By is Searching the Screen.</param>
        private Snapshot Search(Snapshot shot, BarItem item, BgraImage icon, InventorySpot spot)
        {
            int size = InventorySpot.ExpectedIconSize();
            double tolerance = _options.Tolerance();
            var watch = Stopwatch.StartNew();
            IconMatch? match = null;
            string where;
            if (spot == null || !_options.CheckEverySlot())
            {
                // Anything this close is the item (real matches score 0.00–0.02, other icons 0.1 or more), so the other
                // candidates needn't be checked.
                match = IconFinder.Find(shot.Screen, icon, size, goodEnough: Math.Min(tolerance, GoodEnough));
                where = "whole screen";
            }
            else
            {
                var grid = GridOf(shot, spot);
                if (grid != null) match = SlotSearch.Best(shot.Screen, grid, icon, size);
                where = grid == null ? "slots not read" : $"{grid.Rows.Sum(r => r.Count)} slots in {grid.Rows.Count} rows, {grid.Rows.Sum(r => r.Seen.Count(s => !s))} covered";
                if (grid == null || (match.Value.Score > tolerance && !_options.ScrollInventory()))
                {
                    var around = SearchAround(shot.Screen, icon, size, spot, grid, Math.Min(tolerance, GoodEnough));
                    if (around != null && (match == null || around.Value.Score < match.Value.Score)) match = around;
                    where += ", then around them";
                }
            }
            bool found = match != null && match.Value.Score <= tolerance;
            Step($"searched in {watch.ElapsedMilliseconds} ms ({where}): best {(match == null ? "none" : $"{match.Value.Score:F3} at {match.Value.X},{match.Value.Y}, {match.Value.Size} px")} (expected {size} px), {(found ? "found" : "not found")}");

            if (_options.SaveScreenshots()) SaveScreenshot(shot.Screen, match, item.Name, found);
            shot.Found = found ? (shot.Area.X + match.Value.X, shot.Area.Y + match.Value.Y) : ((int, int)?)null;
            return shot;
        }

        /// <summary>The inventory's slots in a screenshot, read once; null if they can't be.</summary>
        private static SlotGridOnScreen GridOf(Snapshot shot, InventorySpot spot)
        {
            if (shot.GridRead) return shot.Grid;
            shot.GridRead = true;
            return shot.Grid = SlotReader.Read(shot.Screen, spot.X, spot.Y, InventorySpot.ExpectedIconSize(),
                regionLeft: Math.Max(0, spot.EmblemX - spot.EmblemSize), regionTop: Math.Max(0, spot.EmblemY - spot.EmblemSize));
        }

        /// <summary>
        /// Looks for the icon in the part of the screen right of and below the inventory's emblem, no further right than
        /// its slots go when they were read: past them could be another window with the same item.
        /// </summary>
        private static IconMatch? SearchAround(BgraImage screen, BgraImage icon, int size, InventorySpot spot, SlotGridOnScreen grid, double goodEnough)
        {
            int left = Math.Max(0, spot.EmblemX), top = Math.Max(0, spot.EmblemY);
            int right = grid == null ? screen.Width : Math.Min(screen.Width, grid.ColumnLefts[grid.ColumnLefts.Count - 1] + grid.Frame + size / 4);
            if (right - left < size || screen.Height - top < size) return null;

            var match = IconFinder.Find(DepositButton.Crop(screen, new System.Drawing.Rectangle(left, top, right - left, screen.Height - top), 1), icon, size, goodEnough: goodEnough,
                coarseSize: FineCoarseSize, candidates: FineCandidates);
            return match == null ? (IconMatch?)null : new IconMatch(match.Value.X + left, match.Value.Y + top, match.Value.Size, match.Value.Score);
        }

        /// <summary>
        /// Parks the cursor before the first look, so no tooltip or hover highlight covers the item, whether the inventory
        /// is open already or about to open under it.
        /// </summary>
        private async Task MoveCursorAwayAsync()
        {
            EnsureAllowed();
            EnsureSafe(chatOpen: false);
            if (!ScreenGrab.TryGetClientArea(GameService.GameIntegration.Gw2Instance.Gw2WindowHandle, out var area))
                throw new AbortException("Couldn't find the game window.");
            SavePlayerCursor();
            ParkCursor(area);
            await Task.Delay(TooltipGoneMs);
            Step("moved the cursor out of the way");
        }

        /// <summary>
        /// Waits for the inventory window to open after the key, until it's fully drawn (its emblem matches exactly
        /// and the slots hold still between two looks), then searches it once. Each look only scores the emblem at
        /// its last place, which takes a millisecond; it's looked for everywhere only while that place isn't known.
        /// </summary>
        /// <param name="item">The item to search the last snapshot for; null to only wait for the window.</param>
        /// <returns>The last snapshot, searched, and the window's place, or null if it never appeared.</returns>
        private async Task<(Snapshot shot, InventorySpot spot)> WaitForInventoryAsync(BarItem item, BgraImage icon)
        {
            var watch = Stopwatch.StartNew();
            Snapshot previous = null;
            InventorySpot previousSpot = null;
            while (true)
            {
                await Task.Delay(PollMs);
                var shot = await CaptureAsync();
                // Checking only the last place takes a millisecond; but if the window hasn't shown up there by the
                // time it should have, the player moved it before closing it, so look everywhere.
                var spot = FindInventory(shot, search: _inventory == null || watch.ElapsedMilliseconds >= LastPlaceGraceMs);
                bool drawn = spot != null && IconFinder.ScoreAt(shot.Screen, _options.InventoryEmblem, spot.EmblemX, spot.EmblemY, spot.EmblemSize, slotMask: false) <= EmblemDrawn;
                if (drawn && previousSpot == spot && !Moved(previous, shot, spot))
                {
                    Step($"inventory drawn after {watch.ElapsedMilliseconds} ms");
                    return (item == null ? shot : Search(shot, item, icon, spot), spot);
                }
                if (watch.ElapsedMilliseconds >= _options.WaitForInventoryMs())
                {
                    // It may have opened somewhere else than last time.
                    Step($"stopped waiting for the inventory after {watch.ElapsedMilliseconds} ms");
                    spot = spot ?? FindInventory(shot, search: true);
                    return (item == null ? shot : Search(shot, item, icon, spot), spot);
                }
                previous = shot;
                previousSpot = drawn ? spot : null;
            }
        }

        /// <summary>
        /// After a scroll, waits for the inventory to stop moving: the game scrolls smoothly over a few frames, and an
        /// item found mid-way would have moved on by the time it's clicked.
        /// </summary>
        /// <returns>The snapshot once still, and whether the inventory moved since <paramref name="before"/>.</returns>
        private async Task<(Snapshot shot, bool moved)> SettleAsync(Snapshot before, InventorySpot spot)
        {
            // Still once two looks in a row are the same.
            var sinceLook = Stopwatch.StartNew();
            var shot = await CaptureAsync();
            for (int look = 0; look < MaxSettleLooks; look++)
            {
                // Taking a picture is often wait enough for the game to have drawn another frame.
                int wait = PollMs - (int)sinceLook.ElapsedMilliseconds;
                if (wait > 0) await Task.Delay(wait);
                sinceLook.Restart();
                var next = await CaptureAsync();
                bool changed = Moved(shot, next, spot);
                shot = next;
                if (!changed) break;
            }
            // Only the still picture is compared: on the way there, the first slot's hover highlight (the cursor was
            // just over it) fades out, which isn't the inventory moving. At the top or bottom nothing else changes.
            return (shot, Moved(before, shot, spot));
        }

        /// <summary>Notes a step of the current use, with the time since it started, for the log.</summary>
        private void Step(string what) => _steps?.AppendLine($"  +{_useWatch.ElapsedMilliseconds,5} ms  {what}");

        /// <summary>
        /// Where the inventory window is in a screenshot, from its emblem, or null if it isn't open. Checks where it
        /// was last seen; with <paramref name="search"/>, then looks everywhere.
        /// </summary>
        private InventorySpot FindInventory(Snapshot shot, bool search)
        {
            var emblem = _options.InventoryEmblem;
            var known = _inventory;
            if (known != null && known.StillAt(shot.Screen, emblem, EmblemTolerance)) return known;
            if (!search) return null;

            var watch = Stopwatch.StartNew();
            var match = InventorySpot.Search(shot.Screen, emblem, EmblemSizeSpread, EmblemDrawn);
            Step($"looked for the inventory everywhere in {watch.ElapsedMilliseconds} ms: best {(match == null ? "none" : $"{match.Value.Score:F3} at {match.Value.X},{match.Value.Y}, {match.Value.Size} px")} (expected {InventorySpot.ExpectedEmblemSize()} px)");
            if (match == null || match.Value.Score > EmblemTolerance) return null;
            return _inventory = InventorySpot.At(match.Value, shot.Screen);
        }

        /// <summary>
        /// Scrolls the inventory up to the top, then from where it was down to the bottom, searching after
        /// every step, until the item is found. The top and bottom are where a step no longer moves anything around the spot.
        /// </summary>
        /// <param name="fromTop">The inventory was just opened: the game opens it at the top, so it's only scrolled down.</param>
        /// <returns>The last snapshot, and how many notches the inventory ended up from where it started.</returns>
        private async Task<(Snapshot shot, int scrolled)> ScrollSearchAsync(BarItem item, BgraImage icon, Snapshot shot, InventorySpot spot, bool fromTop)
        {
            // Surely: at least this far, where a step couldn't be measured and the game may have dropped notches.
            double scrolled = 0, surely = 0;
            int steps = 0;
            _viewBottom = 0;
            foreach (int direction in fromTop ? new[] { 1 } : new[] { -1, 1 })
            {
                // What was passed on the way here has been searched: straight back to about where it started, a notch
                // short, so no row is skipped.
                int back = (int)Math.Abs(surely) - 1;
                if (direction > 0 && back > 0)
                {
                    await ScrollAsync(spot, direction * back);
                    (shot, _) = await SettleAsync(shot, spot);
                    scrolled += direction * back;
                    Step($"scrolled back {back}");
                }
                bool dropped = false; // the last step moved fewer notches than were turned
                while (steps++ < MaxScrollSteps)
                {
                    int notches = NextNotches(shot, spot, direction);
                    var before = shot;
                    await ScrollAsync(spot, direction * notches); // then SettleAsync watches it stop
                    bool moved;
                    (shot, moved) = await SettleAsync(before, spot);
                    Step($"scrolled {(direction < 0 ? "up" : "down")} {notches}{(moved ? "" : ", but nothing moved")}");
                    if (!moved)
                    {
                        // The top (or bottom): what's in view was searched already. The step before was cut short by it,
                        // so a notch measured only then may go further.
                        if (!_notchPixelsSure) _notchPixels = 0;
                        break;
                    }
                    // It wasn't the top or bottom that cut the last step short: the game takes one notch a frame.
                    if (dropped) Step("the game dropped notches in the step before: raise Wait Between Scroll Notches");
                    if (Search(shot, item, icon, spot).Found != null) return (shot, (int)Math.Round(scrolled) + direction * notches);

                    var (travel, lost) = MeasureScroll(before, shot, spot, direction, notches);
                    bool measured = travel > 0 && _notchPixels > 0;
                    scrolled += direction * (measured ? travel / _notchPixels : notches);
                    surely += direction * (measured ? travel / _notchPixels : 1);
                    dropped = measured && travel < (notches - 0.5) * _notchPixels;
                    if (!lost || notches == 1) continue;

                    // Rows may have gone by unseen: back again, and on a notch at a time until one is measured.
                    await ScrollAsync(spot, -direction * notches);
                    (shot, _) = await SettleAsync(shot, spot);
                    scrolled -= direction * notches;
                    surely -= direction;
                    Step("went back: that was too far to see every row");
                }
            }

            if (steps > MaxScrollSteps) Logger.Info("Scrolling never reached the top and bottom of the inventory.");
            return (shot, (int)Math.Round(scrolled));
        }

        /// <summary>
        /// How many notches to scroll next: as many as bring the last row in view to the top (or, going up, the first to
        /// the bottom), so the rest of the view is new and no row is passed over. That row may end up half cut off: it's
        /// been searched, and half of it is enough to measure the step by. One notch until it's known how far a notch goes.
        /// </summary>
        private int NextNotches(Snapshot shot, InventorySpot spot, int direction)
        {
            int chosen = Math.Max(1, _options.ScrollNotches());
            if (!_options.AutoScrollStep()) return chosen;
            var grid = GridOf(shot, spot);
            if (grid == null) return chosen;
            if (_notchPixels <= 0 || _notchPixelsIconSize != InventorySpot.ExpectedIconSize()) return 1;
            var (top, bottom) = ViewOf(grid, spot);
            int most = direction > 0
                ? grid.Rows[grid.Rows.Count - 1].Top + grid.Frame / 2 - top
                : bottom - grid.Frame / 2 - grid.Rows[0].Top;
            return Math.Max(1, Math.Min(MaxAutoNotches, (int)(most / _notchPixels)));
        }

        /// <summary>The top and bottom of the part of the inventory that's in view, as far down as rows have been seen.</summary>
        private (int top, int bottom) ViewOf(SlotGridOnScreen grid, InventorySpot spot)
        {
            _viewBottom = Math.Max(_viewBottom, grid.Rows[grid.Rows.Count - 1].Top + grid.Frame);
            return (Math.Min(spot.GridTop, grid.Rows[0].Top), _viewBottom);
        }

        /// <summary>Measures a scroll step, to choose the next ones by.</summary>
        /// <returns>How many pixels the inventory moved, 0 if that can't be told; and whether it may have moved past rows
        /// that were never in view. With a notch's length known for sure it can't have: the game drops notches, but never
        /// adds any.</returns>
        private (int travel, bool lost) MeasureScroll(Snapshot before, Snapshot after, InventorySpot spot, int direction, int notches)
        {
            if (!_options.AutoScrollStep()) return (0, false);
            var grid = GridOf(before, spot);
            if (grid == null) return (0, false);

            int iconSize = InventorySpot.ExpectedIconSize();
            if (_notchPixelsIconSize != iconSize)
            {
                _notchPixels = 0;
                _notchPixelsSure = false;
            }
            _notchPixelsIconSize = iconSize;
            var watch = Stopwatch.StartNew();
            var (top, bottom) = ViewOf(grid, spot);
            var kind = ScrollShift.Measure(before.Screen, after.Screen, grid, top, bottom, direction, notches, _notchPixels, out int travel);
            if (kind == ShiftKind.Measured)
            {
                double each = (double)travel / notches;
                if (each > _notchPixels + 1)
                {
                    _notchPixels = each; // the first, or further than an earlier one that was cut short
                    _notchPixelsSure = false;
                }
                // A whole number of notches as long as the one known.
                else if (Math.Abs(travel - Math.Round(travel / _notchPixels) * _notchPixels) <= 2) _notchPixelsSure = true;
            }
            bool lost = kind == ShiftKind.Lost && !_notchPixelsSure;
            if (lost) _notchPixels = 0;
            Step($"measured the step in {watch.ElapsedMilliseconds} ms: {(kind == ShiftKind.Measured ? $"{travel} px, {_notchPixels:F1} a notch" : kind == ShiftKind.Ambiguous ? "can't tell, the rows look alike" : "nothing seen before is still in view")}");
            return (kind == ShiftKind.Measured ? travel : 0, lost);
        }

        /// <summary>
        /// Turns the mouse wheel over the spot by <paramref name="notches"/> notches (negative is up), with the cursor
        /// parked in a corner afterwards: an item's tooltip or hover highlight would change the next screenshot.
        /// </summary>
        private async Task ScrollAsync(InventorySpot spot, int notches)
        {
            if (spot == null || notches == 0) return;
            var window = GameService.GameIntegration.Gw2Instance.Gw2WindowHandle;
            if (!ScreenGrab.TryGetClientArea(window, out var area)) return;
            int x = area.X + spot.X, y = area.Y + spot.Y;
            int distance = Math.Sign(notches) * -WheelNotch; // a positive wheel turn scrolls up

            SavePlayerCursor();
            try
            {
                EnsureAllowed();
                EnsureSafe(chatOpen: false);
                Mouse.SetPosition(x, y, true);
                await Task.Delay(_options.ScrollWaitMs()); // GW2 must see the cursor over the inventory before the wheel turns
                for (int notch = 0; notch < Math.Abs(notches); notch++)
                {
                    if (notch > 0) await Task.Delay(_options.NotchGapMs());
                    EnsureAllowed();
                    EnsureSafe(chatOpen: false);
                    // Blish HUD may still have a control (a bar, say) as the one under the cursor, and its mouse
                    // hook would keep the wheel from the game. The next mouse move works it out again.
                    GameService.Input.Mouse.UnsetActiveControl();
                    // Sent as real input; the game ignores wheel messages posted to it.
                    Mouse.RotateWheel(distance, false, x, y, true);
                }
                // The tooltip and hover highlight go, and the scrolled inventory is drawn. When the caller then waits
                // for it to settle, this is only how soon it starts looking.
                await Task.Delay(_options.ScrollAfterMs());
            }
            finally
            {
                ParkCursor(area);
            }
        }

        /// <summary>Whether the inventory around the spot looks different between two screenshots (<see cref="InventorySpot.ColumnMoved"/>).</summary>
        private static bool Moved(Snapshot before, Snapshot after, InventorySpot spot) => spot.ColumnMoved(before.Screen, after.Screen);

        /// <summary>
        /// The game window's own picture, which has nothing of Blish HUD in it. If Windows gives back blank pictures
        /// for it, a copy of the screen instead, with the bars hidden so they can't be mistaken for the item.
        /// </summary>
        private async Task<BgraImage> CaptureScreenAsync(IntPtr window, System.Drawing.Rectangle area)
        {
            // Stops asking for the window's picture for the session after it has come back blank a few times in a row.
            if (WindowCapture.UseWindow)
            {
                var own = ScreenGrab.CaptureWindow(window, area);
                if (own != null) return own;
            }

            await HideBarsAsync();
            return ScreenGrab.Capture(area);
        }

        private async Task HideBarsAsync()
        {
            if (_barsHidden) return;
            _options.HideBars(true);
            _barsHidden = true;
            await Task.Delay(_options.HideBarsMs()); // Blish HUD draws a frame or two without the bars
        }

        /// <summary>
        /// Saves a searched screenshot in the background, one after another: encoding a PNG takes longer than the
        /// search, and the use shouldn't wait for it. Screenshots aren't changed after they're taken.
        /// </summary>
        private void SaveScreenshot(BgraImage screen, IconMatch? match, string what, bool found)
        {
            string safeName = string.Concat(what.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            string name = $"{DateTime.Now:yyyy-MM-dd HH-mm-ss-fff} {safeName} {(found ? "found" : "not found")}.png";
            string directory = _options.ScreenshotDirectory;
            lock (_savingLock)
                _saving = _saving.ContinueWith(_ =>
                {
                    try
                    {
                        Directory.CreateDirectory(directory);
                        ScreenGrab.SaveWithMatch(screen, match, Path.Combine(directory, name));
                        foreach (var old in new DirectoryInfo(directory).GetFiles("*.png")
                                     .OrderByDescending(f => f.Name).Skip(MaxScreenshots))
                            old.Delete();
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn(ex, "Couldn't save the search screenshot.");
                        Blocked.Check(ex, directory);
                    }
                }, TaskScheduler.Default);
        }

        private async Task PressInventoryKeyAsync()
        {
            int delay = _options.KeyDelayMs();
            // Nothing is waited for after it: opening, the window is watched for (Wait for Inventory); closing ends the use.
            await PressBindingAsync(_options.InventoryKey(), delay, "Set Inventory Key in the settings.", EnsureAllowed);
            Step("pressed Inventory Key");
        }

        /// <summary>Clicks (or double-clicks) at a screen position, then parks the cursor in a corner.</summary>
        private async Task ClickAsync(int x, int y, int clicks)
        {
            int hold = _options.HoldClickMs(), gap = _options.ClickGapMs(); // both clicks must land within Windows' double-click time
            SavePlayerCursor();
            bool buttonDown = false;
            try
            {
                EnsureAllowed();
                EnsureSafe(chatOpen: false);
                // sendToSystem: screen coordinates, and real input, as GW2 needs the cursor over the item.
                Mouse.SetPosition(x, y, true);
                await Task.Delay(_options.ClickWaitMs()); // let GW2 see the cursor over the item first
                for (int click = 0; click < clicks; click++)
                {
                    EnsureAllowed();
                    EnsureSafe(chatOpen: false);
                    Mouse.Press(MouseButton.LEFT, x, y, true);
                    buttonDown = true;
                    await Task.Delay(hold); // GW2 reads input once per frame
                    Mouse.Release(MouseButton.LEFT, x, y, true);
                    buttonDown = false;
                    await Task.Delay(gap);
                }
            }
            finally
            {
                // Never leave the left button held down; off the item, so its tooltip doesn't cover the inventory.
                if (buttonDown) Mouse.Release(MouseButton.LEFT, x, y, true);
                if (ScreenGrab.TryGetClientArea(GameService.GameIntegration.Gw2Instance.Gw2WindowHandle, out var area)) ParkCursor(area);
            }
        }

        /// <summary>Remembers where the player had the cursor, the first time a use moves it.</summary>
        private void SavePlayerCursor()
        {
            if (_playerCursor != null) return;
            var position = Mouse.GetPosition();
            _playerCursor = (position.X, position.Y);
        }

        /// <summary>
        /// Moves the cursor to the game window's top right corner while it isn't needed: away from the inventory, so
        /// there's no tooltip or hover highlight in the screenshots, and clear of the game's own corner menus.
        /// </summary>
        private static void ParkCursor(System.Drawing.Rectangle area) =>
            Mouse.SetPosition(area.Right - 1, area.Top, true);

        /// <summary>Puts the cursor back where the player had it, once the use is over.</summary>
        private void RestorePlayerCursor()
        {
            if (_playerCursor is (int x, int y)) Mouse.SetPosition(x, y, true);
            _playerCursor = null;
        }

        /// <summary>A held modifier would turn the clicks and the inventory key into other shortcuts.</summary>
        private static Task ReleaseModifiersAsync() =>
            WaitForModifiersReleasedAsync("Let go of Shift, Ctrl and Alt first.", sendRelease: false);
    }
}
