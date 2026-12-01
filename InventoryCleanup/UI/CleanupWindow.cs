using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Blish_HUD;
using Blish_HUD.Content;
using Blish_HUD.Controls;
using Blish_HUD.Input;
using Bytex.InventoryCleanup.Advice;
using Bytex.InventoryCleanup.Data;
using Bytex.ModuleShared;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Bytex.InventoryCleanup.UI
{
    /// <summary>What the window needs from the module.</summary>
    internal interface ICleanupHost
    {
        CleanupLoader Loader { get; }
        Overrides Overrides { get; }
        AsyncTexture2D IconOf(int itemId);
        /// <summary>The item's English wiki page, if the wiki data has it.</summary>
        string WikiPageOf(int itemId);
        void OpenSettings();
    }

    /// <summary>
    /// The Inventory Cleanup window: a copy of the account's storage, each character's bags, the shared slots, the bank
    /// and the material storage, with every item's advice; and a walkthrough of what to do, step by step.
    /// </summary>
    internal sealed class CleanupWindow : IGridHost, IDisposable
    {
        private const string Walkthrough = "\u0001walkthrough"; // the walkthrough's key among the places
        private const int SideWidth = 200;

        private readonly ICleanupHost _host;
        private readonly StandardWindow _window;
        private readonly Menu _places;
        private readonly TextBox _search;
        private readonly Label _status;
        private readonly AdviceChips _chips;
        private readonly Panel _view;
        private readonly HashSet<AdviceKind> _hidden = new HashSet<AdviceKind>();
        // The walkthrough's steps marked done, for this session.
        private readonly HashSet<AdviceKind> _done = new HashSet<AdviceKind>();
        private string _selected = Walkthrough;
        private Slot _highlight;
        private FlowPanel _content;
        private string _shownKey;

        public CleanupResult Result => _host.Loader.Current;

        public CleanupWindow(ICleanupHost host, Texture2D emblem)
        {
            _host = host;
            // Blish HUD's standard window layout (its window guide's regions), on its own bundled background, which is
            // loaded at once: WindowBase2 reads the texture's size when it's built.
            _window = new StandardWindow(GameService.Content.GetTexture("controls/window/502049"),
                new Rectangle(40, 26, 913, 691), new Rectangle(70, 71, 839, 605))
            {
                Parent = GameService.Graphics.SpriteScreen,
                Title = "Inventory Cleanup",
                Emblem = emblem,
                Id = "bytex.inventorycleanup.window",
                SavesPosition = true,
            };
            var area = _window.ContentRegion;

            var side = new Panel { Parent = _window, Location = new Point(0, 0), Size = new Point(SideWidth, area.Height), ShowTint = true, CanScroll = true };
            _places = new Menu { Parent = side, Width = SideWidth - 10, MenuItemHeight = 30, CanSelect = true };

            int left = SideWidth + 12, width = area.Width - left - 4;
            _search = new TextBox { Parent = _window, Location = new Point(left, 2), Width = 240, PlaceholderText = "Search items" };
            _search.TextChanged += (_, __) => _content?.Invalidate();
            var refresh = new StandardButton
            {
                Parent = _window, Location = new Point(left + 250, 0), Width = 110, Text = "Refresh",
                BasicTooltipText = "Read your bags, bank and material storage again. The GW2 API updates them every few minutes, so very recent changes may not show yet.",
            };
            refresh.Click += (_, __) => _ = _host.Loader.RefreshAsync();
            var settings = new StandardButton
            {
                Parent = _window, Location = new Point(left + 365, 0), Width = 90, Text = "Settings",
                BasicTooltipText = "Open Inventory Cleanup's settings: Display in Inventory, prices, and the items you chose to keep.",
            };
            settings.Click += (_, __) => _host.OpenSettings();
            _status = new Label
            {
                Parent = _window, Location = new Point(left + 465, 0), Size = new Point(width - 465, 30),
                Font = GameService.Content.DefaultFont12, WrapText = true, TextColor = Color.LightGray, VerticalAlignment = VerticalAlignment.Middle,
            };
            _chips = new AdviceChips(_hidden) { Parent = _window, Location = new Point(left, 36), Size = new Point(width, 50) };
            _chips.Changed += () => _content?.Invalidate();
            _view = new Panel { Parent = _window, Location = new Point(left, 92), Size = new Point(width, area.Height - 92) };

            _host.Loader.Updated += Loader_Updated;
            _host.Overrides.Changed += OnOverridesChanged;
        }

        public bool Visible => _window.Visible;

        public void Toggle()
        {
            if (_window.Visible) _window.Hide();
            else Open();
        }

        public void Open()
        {
            Rebuild();
            _window.Show();
            var current = Result;
            if (current == null || DateTime.UtcNow - current.Account.LoadedUtc > TimeSpan.FromMinutes(2)) _ = _host.Loader.RefreshAsync();
        }

        private void Loader_Updated()
        {
            if (_window.Visible) Rebuild();
        }

        private void OnOverridesChanged() => _ = _host.Loader.ReadviseAsync();

        // ---- Building ----

        private void Rebuild()
        {
            var result = Result;
            string problems = result == null ? "" : string.Join(" ", result.Problems);
            _status.Text = !string.IsNullOrEmpty(_host.Loader.Status) ? _host.Loader.Status
                : result == null ? (_host.Loader.CanRead ? "Loading…" : "Add an API key with the account, characters and inventories permissions in Blish HUD's settings.")
                : $"Read {Ago(result.Account.LoadedUtc)}. {problems}";

            BuildPlaces(result);
            ShowSelected();
        }

        private void BuildPlaces(CleanupResult result)
        {
            foreach (var child in _places.Children.ToArray()) child.Dispose();
            AddPlace(Walkthrough, "Walkthrough", SettingsWindow.Icons.List, result == null ? 0 : result.Counts().Where(c => Advices.IsAction(c.Key)).Sum(c => c.Value));
            if (result == null) return;
            foreach (var place in result.Account.Places)
            {
                int actions = place.Slots.Count(s => s.Verdict != null && Advices.IsAction(s.Verdict.Advice));
                int icon = place.Kind switch
                {
                    PlaceKind.SharedSlots => SettingsWindow.Icons.Key,
                    PlaceKind.Bank => SettingsWindow.Icons.Chest,
                    PlaceKind.Materials => SettingsWindow.Icons.Layouts,
                    _ => SettingsWindow.Icons.Bag,
                };
                AddPlace(Key(place), place.Name, icon, actions);
            }
        }

        private void AddPlace(string key, string name, int icon, int actions)
        {
            var item = _places.AddMenuItem(actions > 0 ? $"{name} ({actions})" : name, AsyncTexture2D.FromAssetId(icon));
            item.BasicTooltipText = actions > 0 ? $"{actions} {(actions == 1 ? "item" : "items")} to do something with." : null;
            item.Click += (_, __) =>
            {
                _selected = key;
                _highlight = null;
                ShowSelected();
            };
            if (key == _selected) item.Select();
        }

        private static string Key(Place place) => $"{place.Kind}:{place.Name}";

        private void ShowSelected()
        {
            // Rebuilt as the data loads and changes: the same place keeps where it was scrolled to.
            int scroll = _content != null && _shownKey == _selected ? _content.VerticalScrollOffset : 0;
            _shownKey = _selected;
            _content?.Dispose();
            _content = new FlowPanel
            {
                Parent = _view, Size = _view.Size, FlowDirection = ControlFlowDirection.SingleTopToBottom,
                ControlPadding = new Vector2(0, 8), OuterControlPadding = new Vector2(0, 4), CanScroll = true,
            };
            var result = Result;
            if (result == null) return;
            var place = result.Account.Places.FirstOrDefault(p => Key(p) == _selected);
            if (place == null) _selected = Walkthrough;

            var shownCounts = (place == null ? result.Account.AllSlots : place.Slots)
                .Where(s => s.Verdict != null && Advices.IsAction(s.Verdict.Advice))
                .GroupBy(s => s.Verdict.Advice).ToDictionary(g => g.Key, g => g.Count());
            _chips.Counts = shownCounts;

            if (place == null) BuildWalkthrough(result);
            else BuildPlace(place);
            if (_highlight == null && scroll > 0) _content.VerticalScrollOffset = scroll;
        }

        private void BuildPlace(Place place)
        {
            var grid = new SlotGrid(this, place.Sections) { Parent = _content, Width = _content.ContentRegion.Width - 20, Highlight = _highlight };
            grid.SlotClicked += slot => grid.Highlight = grid.Highlight == slot ? null : slot;
            if (_highlight != null)
            {
                var bounds = grid.BoundsOf(_highlight);
                if (bounds != Rectangle.Empty) _content.VerticalScrollOffset = Math.Max(0, bounds.Y - 60);
            }
        }

        private void BuildWalkthrough(CleanupResult result)
        {
            int width = _content.ContentRegion.Width - 20;
            int step = 0;
            var all = result.Account.AllSlots.Where(s => s.Verdict != null).ToList();
            foreach (var advice in Advices.Actions)
            {
                var slots = all.Where(s => s.Verdict.Advice == advice && (s.Place.Kind != PlaceKind.Materials || advice == AdviceKind.Refine)).ToList();
                if (slots.Count == 0) continue;
                step++;
                bool done = _done.Contains(advice);

                var card = new FlowPanel
                {
                    Parent = _content, Width = width, HeightSizingMode = SizingMode.AutoSize, ShowBorder = true,
                    FlowDirection = ControlFlowDirection.SingleTopToBottom, OuterControlPadding = new Vector2(10, 8), ControlPadding = new Vector2(0, 6),
                };
                var header = new Panel { Parent = card, Width = width - 24, Height = 28 };
                int value = slots.Sum(s => s.Count * (advice == AdviceKind.SellToVendor ? s.Verdict.Vendor ?? 0
                    : advice == AdviceKind.SellOnTradingPost ? s.Verdict.TradingPost ?? 0 : 0));
                _ = new Label
                {
                    Parent = header, Location = Point.Zero, Size = new Point(width - 150, 28), Font = GameService.Content.DefaultFont18,
                    TextColor = Advices.ColorOf(advice),
                    Text = $"{step}. {Advices.Label(advice)}: {slots.Count} {(slots.Count == 1 ? "slot" : "slots")}" + (value > 0 ? $", about {Advices.Coins(value)}" : ""),
                };
                var tick = new Checkbox { Parent = header, Location = new Point(width - 110, 5), Text = "Done", Checked = done };
                tick.CheckedChanged += (_, e) =>
                {
                    if (e.Checked) _done.Add(advice);
                    else _done.Remove(advice);
                    ShowSelected();
                };
                if (done) continue;

                _ = new LinesControl(new[] { new Line { Text = Advices.Instruction(advice), Color = Color.LightGray } }, width - 24) { Parent = card };
                var groups = slots.GroupBy(s => s.Place).Select(g => new Section { Place = g.Key, Title = g.Key.Name, Slots = g.ToList() });
                var grid = new SlotGrid(this, groups) { Parent = card, Width = width - 24, ShowSectionCounts = false };
                grid.SlotClicked += GoTo;
            }

            if (step == 0)
                _ = new Label
                {
                    Parent = _content, Width = width, AutoSizeHeight = true, WrapText = true, Font = GameService.Content.DefaultFont16,
                    Text = "Nothing to do: everything is where it should be.",
                };
        }

        /// <summary>Shows the slot in its place's view, framed.</summary>
        private void GoTo(Slot slot)
        {
            _selected = Key(slot.Place);
            _highlight = slot;
            Rebuild();
        }

        // ---- IGridHost ----

        public AsyncTexture2D IconOf(int itemId) => _host.IconOf(itemId);

        public bool Shown(Slot slot)
        {
            var advice = slot.Verdict?.Advice ?? AdviceKind.NoAdvice;
            if (_hidden.Count > 0 && (!Advices.IsAction(advice) || _hidden.Contains(advice))) return false;
            string search = _search.Text?.Trim();
            if (string.IsNullOrEmpty(search)) return true;
            var item = Result?.Item(slot.ItemId);
            return item?.Name != null && item.Name.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        public IEnumerable<ContextMenuStripItem> MenuFor(Slot slot)
        {
            var item = Result?.Item(slot.ItemId);
            if (item == null) yield break;
            var overrides = _host.Overrides;
            bool chosen = overrides.TryGet(item.Id, out var current);

            ContextMenuStripItem Add(string text, Action action, string tooltip)
            {
                var menuItem = new ContextMenuStripItem(text) { BasicTooltipText = tooltip };
                menuItem.Click += (_, __) => action();
                return menuItem;
            }

            if (!(chosen && current == AdviceKind.Keep))
                yield return Add("Always Keep", () => overrides.Set(item.Id, item.Name, AdviceKind.Keep),
                    $"Never advise doing anything with {item.Name}. Undo it in the settings' Kept Items tab, or with Reset Advice.");
            yield return new ContextMenuStripItem("Set Advice")
            {
                BasicTooltipText = "Choose the advice for this item yourself; it's used wherever you have it.",
                Submenu = new ContextMenuStrip(() => Advices.Actions.Concat(new[] { AdviceKind.Keep })
                    .Select(advice => Add(Advices.Label(advice), () => overrides.Set(item.Id, item.Name, advice), $"Advise {Advices.Label(advice)} for {item.Name}."))),
            };
            if (chosen)
                yield return Add("Reset Advice", () => overrides.Remove(item.Id), "Go back to the module's own advice for this item.");
            if (!string.IsNullOrEmpty(item.ChatLink))
                yield return Add("Copy Chat Link", () => _ = ClipboardUtil.WindowsClipboardService.SetTextAsync(item.ChatLink),
                    "Copy the item's chat link, to paste in chat.");
            yield return Add("Open Wiki", () => OpenWiki(item), "Open the item's page on the official wiki in your browser.");
        }

        private void OpenWiki(ItemInfo item)
        {
            string page = _host.WikiPageOf(item.Id);
            string url = page != null
                ? "https://wiki.guildwars2.com/wiki/" + Uri.EscapeDataString(page.Replace(' ', '_'))
                : "https://wiki.guildwars2.com/index.php?search=" + Uri.EscapeDataString(item.ChatLink ?? item.Name);
            try { Process.Start(url); }
            catch (Exception ex) { Notify.Warning(InventoryCleanupModule.ModuleName, "Couldn't open the browser."); Logger.GetLogger<CleanupWindow>().Warn(ex, url); }
        }

        private static string Ago(DateTime utc)
        {
            var age = DateTime.UtcNow - utc;
            if (age < TimeSpan.FromMinutes(1)) return "just now";
            if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
            return $"at {utc.ToLocalTime():t}";
        }

        public void Dispose()
        {
            _host.Loader.Updated -= Loader_Updated;
            _host.Overrides.Changed -= OnOverridesChanged;
            _window.Dispose();
        }
    }

    /// <summary>
    /// A chip for each advice, in its colour with how many slots have it; clicking one shows only the chosen advice
    /// (several can be chosen), and clicking all of them off shows everything again.
    /// </summary>
    internal sealed class AdviceChips : Control
    {
        private const int ChipHeight = 22;
        private const int Gap = 6;

        private readonly HashSet<AdviceKind> _hidden;
        private readonly List<(Rectangle bounds, AdviceKind advice)> _chips = new List<(Rectangle, AdviceKind)>();
        private Dictionary<AdviceKind, int> _counts = new Dictionary<AdviceKind, int>();
        // The advice chosen to show; empty shows them all.
        private readonly HashSet<AdviceKind> _chosen = new HashSet<AdviceKind>();

        public event Action Changed;

        public AdviceChips(HashSet<AdviceKind> hidden) => _hidden = hidden;

        public Dictionary<AdviceKind, int> Counts
        {
            set
            {
                _counts = value ?? new Dictionary<AdviceKind, int>();
                _chosen.IntersectWith(_counts.Keys);
                Apply();
                Layout();
            }
        }

        private void Layout()
        {
            _chips.Clear();
            var font = GameService.Content.DefaultFont12;
            int x = 0, y = 0;
            foreach (var advice in Advices.Actions.Where(_counts.ContainsKey))
            {
                string text = $"{Advices.Label(advice)} {_counts[advice]}";
                int width = (int)font.MeasureString(text).Width + 16;
                if (x > 0 && x + width > Width) { x = 0; y += ChipHeight + 4; }
                _chips.Add((new Rectangle(x, y, width, ChipHeight), advice));
                x += width + Gap;
            }
        }

        private void Apply()
        {
            _hidden.Clear();
            if (_chosen.Count == 0) return;
            foreach (var advice in Advices.Actions) if (!_chosen.Contains(advice)) _hidden.Add(advice);
            _hidden.Add(AdviceKind.Keep);
            _hidden.Add(AdviceKind.NoAdvice);
        }

        protected override void OnClick(MouseEventArgs e)
        {
            base.OnClick(e);
            foreach (var (bounds, advice) in _chips)
            {
                if (!bounds.Contains(RelativeMousePosition)) continue;
                if (!_chosen.Remove(advice)) _chosen.Add(advice);
                Apply();
                Changed?.Invoke();
                return;
            }
        }

        protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
        {
            var pixel = ContentService.Textures.Pixel;
            var font = GameService.Content.DefaultFont12;
            var mouse = RelativeMousePosition;
            foreach (var (rect, advice) in _chips)
            {
                var color = Advices.ColorOf(advice);
                bool on = _chosen.Count == 0 || _chosen.Contains(advice);
                spriteBatch.DrawOnCtrl(this, pixel, rect, color * (on ? 0.85f : 0.25f));
                if (MouseOver && rect.Contains(mouse)) spriteBatch.DrawOnCtrl(this, pixel, rect, Color.White * 0.2f);
                spriteBatch.DrawStringOnCtrl(this, $"{Advices.Label(advice)} {_counts[advice]}", font, rect, on ? Color.Black : Color.White,
                    false, HorizontalAlignment.Center, VerticalAlignment.Middle);
            }
            if (_chips.Count == 0)
                spriteBatch.DrawStringOnCtrl(this, "Nothing to do here.", font, new Rectangle(0, 0, Width, ChipHeight), Color.LightGray,
                    false, HorizontalAlignment.Left, VerticalAlignment.Middle);
        }
    }
}
