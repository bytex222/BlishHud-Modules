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
        public Func<bool> SaveScreenshots;
        public string ScreenshotDirectory;
    }

    /// <summary>
    /// Looks at the game a few times a second while Display in Inventory is on: finds the inventory window by its
    /// emblem (as Quick Item does), reads its slot grid, works out which item is in each visible slot (predicted from
    /// the API, checked against the icons) and gives the overlay its markers. Only while in game, with the game focused
    /// and the map closed. Runs on its own task, off Blish HUD's update thread.
    /// </summary>
    internal sealed class InventoryWatcher
    {
        private static readonly Logger Logger = Logger.GetLogger<InventoryWatcher>();

        // Looks while the inventory is open, and while waiting for it to open.
        private const int OpenLookMs = 250;
        private const int ClosedLookMs = 500;
        // When the game window's own picture can't be had, the screen is copied, with the markers hidden: less often.
        private const int ScreenCopyLookMs = 1000;
        // The emblem scores 0.00 with the inventory open and about 0.1 while it fades in; nothing else below 0.3.
        private const double EmblemTolerance = 0.2;
        private const double EmblemSizeSpread = 0.15;
        // A full search for the emblem takes about 0.15 s, so it's done at most this often while the window isn't where it was.
        private static readonly TimeSpan FullSearchEvery = TimeSpan.FromSeconds(2.5);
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

        private readonly WatchOptions _options;
        private readonly CleanupLoader _loader;
        private readonly IconCache _icons;
        private readonly BgraImage _emblem;
        private readonly InventoryOverlay _overlay;
        private readonly SlotMatcher _matcher = new SlotMatcher();

        private InventorySpot _spot;
        private DateTime _lastFullSearch = DateTime.MinValue;
        // The last grid read, to tell scrolling from the grid's place changing between looks.
        private SlotGridOnScreen _lastGrid;
        private DateTime _lastGridAt = DateTime.MinValue;
        // The markers last shown, by slot, with when each slot's item was last found.
        private Dictionary<Rectangle, (Mark mark, DateTime found)> _held = new Dictionary<Rectangle, (Mark, DateTime)>();
        private DateTime _lastCharacterRefresh = DateTime.UtcNow;
        private DateTime _lastScreenshot = DateTime.MinValue;

        // The candidates for the current result and character, with their icons as they load.
        private CleanupResult _candidatesFor;
        private string _candidatesCharacter;
        private List<Candidate> _candidates = new List<Candidate>();
        private readonly Dictionary<int, BgraImage> _iconsByItem = new Dictionary<int, BgraImage>();
        private Task _loadingIcons = Task.CompletedTask;

        public InventoryWatcher(WatchOptions options, CleanupLoader loader, IconCache icons, BgraImage emblem, InventoryOverlay overlay)
        {
            _options = options;
            _loader = loader;
            _icons = icons;
            _emblem = emblem;
            _overlay = overlay;
        }

        public void Start() => Task.Run(LoopAsync);

        private async Task LoopAsync()
        {
            var ct = ModuleLifetime.Token;
            while (!ct.IsCancellationRequested)
            {
                int wait = ClosedLookMs;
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
                    _overlay.State = null;
                    wait = 2000;
                }
                try { await Task.Delay(wait, ct); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <returns>How long to wait before the next look, in milliseconds.</returns>
        private async Task<int> LookAsync(CancellationToken ct)
        {
            var gw2 = GameService.GameIntegration.Gw2Instance;
            var mumble = GameService.Gw2Mumble;
            if (!_options.Enabled() || !gw2.IsInGame || !gw2.Gw2HasFocus || mumble.UI.IsMapOpen)
            {
                Clear();
                return ClosedLookMs;
            }
            // Typing in chat or the inventory's search box: the inventory doesn't move, so what's shown stays.
            if (mumble.UI.IsTextInputFocused) return OpenLookMs;

            var result = _loader.Current;
            if (result == null)
            {
                if (!_loader.Loading && _loader.CanRead) _ = _loader.RefreshAsync();
                Clear();
                return ClosedLookMs;
            }

            string name = mumble.PlayerCharacter.Name;
            UpdateCandidates(result, name, ct);

            var window = gw2.Gw2WindowHandle;
            if (!Gw2Window.TryGetClientArea(window, out var client)) return ClosedLookMs;
            var area = new Rectangle(client.X, client.Y, client.Width, client.Height);
            var (image, screenCopy) = await CaptureAsync(window, area);
            if (image == null) return ClosedLookMs;

            var spot = FindInventory(image);
            if (spot == null)
            {
                Clear();
                return screenCopy ? ScreenCopyLookMs : ClosedLookMs;
            }

            int iconSize = InventorySpot.ExpectedIconSize();
            var grid = SlotReader.Read(image, spot.X, spot.Y, iconSize);
            var now = DateTime.UtcNow;
            if (grid == null)
            {
                // The window is still there: a tooltip or a menu over the first slot, say. The last markers stay a moment.
                if (now - _lastGridAt > HoldGrid) Clear();
                SaveScreenshot(image, spot, null, null, "no slot grid");
                return screenCopy ? ScreenCopyLookMs : OpenLookMs;
            }

            // Scrolling (or resized): the grid's rows have moved since the last look, so markers would be drawn where
            // the slots were. None are shown until two looks agree. Read from the frames, so a slot's hover highlight
            // or an animated icon doesn't count as moving.
            bool moving = _lastGrid != null && Moved(_lastGrid, grid);
            _lastGrid = grid;
            _lastGridAt = now;
            if (moving)
            {
                _held.Clear();
                _overlay.State = new OverlayState { Moving = true };
                return OpenLookMs;
            }

            var character = result.Character(name);
            List<Candidate> candidates;
            lock (_iconsByItem) candidates = _candidates;
            var marks = Hold(_matcher.Match(image, grid, iconSize, character, IconOf, candidates), grid, now);
            _overlay.State = new OverlayState { Marks = marks };
            SaveScreenshot(image, spot, grid, marks, _matcher.LastLayoutText);

            // Slots that don't match what the API says: read the character's bags again (the API updates every few minutes).
            int slots = grid.Rows.Sum(r => r.Count);
            bool stale = _matcher.LastMismatches >= 3 && _matcher.LastMismatches * 3 >= slots && now - _lastCharacterRefresh > MismatchRefreshAfter;
            if (!string.IsNullOrEmpty(name) && (stale || now - _lastCharacterRefresh > CharacterRefreshEvery))
            {
                _lastCharacterRefresh = now;
                _ = _loader.RefreshCharacterAsync(name);
            }
            return screenCopy ? ScreenCopyLookMs : OpenLookMs;
        }

        private void Clear()
        {
            _overlay.State = null;
            _lastGrid = null;
            _lastGridAt = DateTime.MinValue;
            _held.Clear();
        }

        /// <summary>Whether the grid has moved: its first row, first column or slot size isn't where it was (a pixel either way is the same place).</summary>
        private static bool Moved(SlotGridOnScreen a, SlotGridOnScreen b) =>
            a.Rows.Count == 0 || b.Rows.Count == 0 || Math.Abs(a.Rows[0].Top - b.Rows[0].Top) > 1
            || Math.Abs(a.ColumnLefts[0] - b.ColumnLefts[0]) > 1 || Math.Abs(a.Frame - b.Frame) > 1 || a.Columns != b.Columns;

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

        // ---- Pictures ----

        private async Task<(BgraImage image, bool screenCopy)> CaptureAsync(IntPtr window, Rectangle area)
        {
            if (area.Width <= 0 || area.Height <= 0) return (null, false);
            if (WindowCapture.UseWindow)
            {
                var pixels = WindowCapture.FromWindow(window, area);
                if (pixels != null) return (new BgraImage(area.Width, area.Height, pixels), false);
            }
            // The screen has the markers on it: hidden for the copy.
            _overlay.HiddenForCapture = true;
            try
            {
                await Task.Delay(60); // Blish HUD draws a frame or two without them
                var pixels = WindowCapture.FromScreen(area);
                return (pixels == null ? null : new BgraImage(area.Width, area.Height, pixels), true);
            }
            finally
            {
                _overlay.HiddenForCapture = false;
            }
        }

        /// <summary>The inventory window's place, from its emblem: where it was last time, or, now and then, searched for everywhere.</summary>
        private InventorySpot FindInventory(BgraImage image)
        {
            var known = _spot;
            if (known != null && known.ClientWidth == image.Width && known.ClientHeight == image.Height
                && IconFinder.ScoreAt(image, _emblem, known.EmblemX, known.EmblemY, known.EmblemSize, slotMask: false) <= EmblemTolerance)
                return known;
            if (DateTime.UtcNow - _lastFullSearch < FullSearchEvery) return null;
            _lastFullSearch = DateTime.UtcNow;

            int expected = InventorySpot.EmblemSizeFor(InventorySpot.ExpectedIconSize());
            var match = IconFinder.Find(image, _emblem, expected, slotMask: false, sizeSpread: EmblemSizeSpread, goodEnough: 0.03);
            if (match == null || match.Value.Score > EmblemTolerance) return null;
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
