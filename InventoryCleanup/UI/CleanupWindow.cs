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
        /// <summary>How the window marks each slot's advice.</summary>
        Overlay.MarkerStyle WindowMarkerStyle { get; }
        /// <summary>How a character's bags are laid out: each under its heading, all in one run, or only the slots with an item.</summary>
        BagView BagView { get; set; }
        SavedSearches SavedSearches { get; }
        ExternalLinks Links { get; }
        /// <summary>What the search looks through, from the settings.</summary>
        SearchOptions SearchOptions { get; }
        /// <summary>The Group By a new search starts with.</summary>
        SearchGrouping DefaultGrouping { get; }
        /// <summary>Put the cursor in the search box whenever the window opens.</summary>
        bool FocusSearchOnOpen { get; }
        /// <summary>While the window is open, read the account again after this many minutes.</summary>
        int RefreshMinutes { get; }
    }

    /// <summary>
    /// The Inventory Cleanup window: a copy of the account's storage, each character's bags, the shared slots, the bank
    /// and the material storage, with every item's advice; and a walkthrough of what to do, step by step.
    /// </summary>
    internal sealed class CleanupWindow : IGridHost, ISearchHost, IDisposable
    {
        private const string Walkthrough = "\u0001walkthrough"; // the walkthrough's key among the places
        private const string SearchKey = "\u0001search"; // the unsaved search's
        private const string SavedPrefix = "\u0001saved:"; // a saved search's, followed by its id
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
        // The place the walkthrough shows (a character, the shared slots, bank or material storage); null for all.
        private string _walkthroughPlace;
        private Slot _highlight;
        private FlowPanel _content;
        private string _shownKey;
        private readonly AsyncTexture2D _searchIcon;
        // The magnifier with a heart: a saved search without an item's icon.
        private readonly AsyncTexture2D _savedIcon;
        // The backpack for each character, bundled with the module.
        private readonly AsyncTexture2D _inventoryIcon;
        // The bag for material storage, bundled too.
        private readonly AsyncTexture2D _bagIcon;
        // The walkthrough's list, the shared slots' key and the bank's chest, bundled for the same reason: from Blish
        // HUD's asset cache they sometimes never showed (see InventoryCleanupModule.IconOf).
        private readonly AsyncTexture2D _walkthroughIcon;
        private readonly AsyncTexture2D _sharedSlotsIcon;
        private readonly AsyncTexture2D _bankIcon;
        // The unsaved search; a saved one keeps its own query.
        private SearchQuery _query;
        private SearchView _searchView;
        private bool _searchQueued;
        // Set while the window itself puts a search's text in the box, which isn't the player typing.
        private bool _settingText;
        private DateTime _lastAutoRefresh = DateTime.UtcNow;
        // The status line is written again this often, for its "Read … ago".
        private static readonly TimeSpan StatusEvery = TimeSpan.FromSeconds(30);
        private DateTime _statusAt;

        public CleanupResult Result => _host.Loader.Current;

        public CleanupWindow(ICleanupHost host, Texture2D emblem, Texture2D searchIcon, Texture2D savedIcon, Texture2D inventoryIcon, Texture2D bagIcon,
            Texture2D walkthroughIcon, Texture2D sharedSlotsIcon, Texture2D bankIcon)
        {
            _host = host;
            _searchIcon = searchIcon;
            _savedIcon = savedIcon;
            _inventoryIcon = inventoryIcon;
            _bagIcon = bagIcon;
            _walkthroughIcon = walkthroughIcon;
            _sharedSlotsIcon = sharedSlotsIcon;
            _bankIcon = bankIcon;
            _query = new SearchQuery { Grouping = host.DefaultGrouping };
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
            _search = new TextBox { Parent = _window, Location = new Point(left, 2), Width = 240, PlaceholderText = PlacePlaceholder };
            _search.TextChanged += Search_TextChanged;
            _search.EnterPressed += Search_EnterPressed;
            var clear = new StandardButton
            {
                Parent = _window, Location = new Point(left + 245, 0), Width = 70, Text = "Clear",
                BasicTooltipText = "Empty the search box.",
            };
            clear.Click += (_, __) =>
            {
                _search.Text = "";
                _search.Focused = true;
            };
            var refresh = new StandardButton
            {
                Parent = _window, Location = new Point(left + 320, 0), Width = 110, Text = "Refresh",
                BasicTooltipText = "Read your bags, bank and material storage again. The GW2 API updates them every few minutes, so very recent changes may not show yet.",
            };
            refresh.Click += (_, __) => _ = _host.Loader.RefreshAsync();
            var settings = new StandardButton
            {
                Parent = _window, Location = new Point(left + 435, 0), Width = 90, Text = "Settings",
                BasicTooltipText = "Open Inventory Cleanup's settings: Display in Inventory, prices, and the items you chose to keep.",
            };
            settings.Click += (_, __) => _host.OpenSettings();
            // A line of its own under the search box and buttons, as tall as its text needs (see LayOut).
            _status = new Label
            {
                Parent = _window, Location = new Point(left, 34), Size = new Point(width, 16),
                Font = GameService.Content.DefaultFont12, WrapText = true, TextColor = Color.LightGray, VerticalAlignment = VerticalAlignment.Top,
            };
            // As tall as its rows of chips (see AdviceChips.Layout); the view below follows it.
            _chips = new AdviceChips(_hidden) { Parent = _window, Location = new Point(left, 54), Size = new Point(width, AdviceChips.ChipHeight) };
            _chips.Changed += () =>
            {
                if (IsSearch) QueueSearch();
                else _content?.Invalidate();
            };
            _view = new Panel { Parent = _window, Location = new Point(left, _chips.Bottom + 4), Size = new Point(width, area.Height - _chips.Bottom - 4) };
            _chips.Resized += (_, __) => PlaceView();

            _host.Loader.StatusChanged += Loader_StatusChanged;
            _host.Loader.ResultChanged += Loader_ResultChanged;
            _host.Overrides.Changed += OnOverridesChanged;
            _host.SavedSearches.Changed += SavedSearches_Changed;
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
            if (_host.FocusSearchOnOpen) FocusSearch();
            var current = Result;
            if (current == null || current.FromCache || DateTime.UtcNow - current.Account.LoadedUtc > TimeSpan.FromMinutes(Math.Max(1, _host.RefreshMinutes))) _ = _host.Loader.RefreshAsync();
        }

        /// <summary>Shows the Search (the one last shown, saved or not), with the cursor in the search box, its text selected.</summary>
        public void OpenSearch(string text = null)
        {
            if (!IsSearch || text != null) _selected = SearchKey;
            if (text != null) _query.Text = text;
            _highlight = null;
            if (_window.Visible) Rebuild();
            else Open();
            FocusSearch();
        }

        /// <summary>The Search Hotkey: opens the Search, or closes the window while the Search is shown.</summary>
        public void ToggleSearch()
        {
            if (_window.Visible && IsSearch) _window.Hide();
            else OpenSearch();
        }

        private void FocusSearch()
        {
            _search.Focused = true;
            _search.SelectionStart = 0;
            _search.SelectionEnd = _search.Length;
        }

        /// <summary>Called every frame: while the window is open, reads the account again every Refresh While Open minutes.</summary>
        public void Update()
        {
            if (!_window.Visible) return;
            // "Read 3 min ago" kept true while the window stays open.
            if (DateTime.UtcNow - _statusAt >= StatusEvery) SetStatus(StatusText());
            if (_host.Loader.Loading) return;
            var current = Result;
            var every = TimeSpan.FromMinutes(Math.Max(1, _host.RefreshMinutes));
            if (current == null || DateTime.UtcNow - current.Account.LoadedUtc < every || DateTime.UtcNow - _lastAutoRefresh < every) return;
            _lastAutoRefresh = DateTime.UtcNow;
            _ = _host.Loader.RefreshAsync();
        }

        /// <summary>Only the status line: rebuilding the view would close any menu, list or tooltip the player has open.</summary>
        private void Loader_StatusChanged()
        {
            if (_window.Visible) SetStatus(StatusText());
        }

        private void Loader_ResultChanged()
        {
            if (_window.Visible) Rebuild();
        }

        private void OnOverridesChanged() => _ = _host.Loader.ReadviseAsync();

        // ---- Building ----

        private void Rebuild()
        {
            SetStatus(StatusText());
            BuildPlaces(Result);
            ShowSelected();
        }

        /// <summary>The status line: what's loading, or when the list was read and what the data couldn't tell.</summary>
        private string StatusText()
        {
            var result = Result;
            var loader = _host.Loader;
            string status = loader.Status;
            if (result?.FromCache == true)
                return $"Saved list from {result.Account.LoadedUtc.ToLocalTime():g}{(result.HasAdvice ? ", with its advice" : ", no advice yet")}. "
                       + (!string.IsNullOrEmpty(status) ? status : loader.Loading ? "Reading your items again…" : "Refresh to read your items again.");
            if (!string.IsNullOrEmpty(status)) return status;
            if (result == null)
                return loader.Loading || loader.CanRead ? "Loading…" : "Add an API key with the account, characters and inventories permissions in Blish HUD's settings.";
            return $"Read {Ago(result.Account.LoadedUtc)}. {string.Join(" ", result.Problems)}";
        }

        /// <summary>
        /// Puts the status line's text up, as many lines as it needs (each whole, none cut off), and moves the chips and
        /// the view below it.
        /// </summary>
        private void SetStatus(string text)
        {
            _statusAt = DateTime.UtcNow;
            if (text == _status.Text) return;
            var font = _status.Font;
            int lines = Math.Max(1, LinesControl.Wrap(text, font, _status.Width - 4).Count);
            int height = lines * font.LineHeight + 2;
            _status.Text = text;
            _status.BasicTooltipText = text;
            if (_status.Height == height) return;
            _status.Height = height;
            _chips.Top = _status.Bottom + 4;
            PlaceView();
        }

        /// <summary>Puts the view right below the chips, filling the rest of the window.</summary>
        private void PlaceView()
        {
            int top = _chips.Bottom + 4;
            if (_view.Top == top) return;
            _view.Top = top;
            _view.Height = _window.ContentRegion.Height - top;
            if (_content != null) _content.Size = _view.Size;
        }

        private void BuildPlaces(CleanupResult result)
        {
            foreach (var child in _places.Children.ToArray()) child.Dispose();
            // The Search first (its saved searches are in its view), then the walkthrough and the places.
            var search = AddPlace(SearchKey, "Search", _searchIcon, 0);
            search.BasicTooltipText = "Find items anywhere on your account: bags, equipped gear, bank, material storage, Legendary Armory and the Trading Post.";
            AddPlace(Walkthrough, "Walkthrough", _walkthroughIcon, result == null ? 0 : result.Counts().Where(c => Advices.IsAction(c.Key)).Sum(c => c.Value));
            foreach (var place in Ordered(result))
            {
                int actions = place.Slots.Count(s => s.Verdict != null && Advices.IsAction(s.Verdict.Advice));
                var icon = place.Kind switch
                {
                    PlaceKind.SharedSlots => _sharedSlotsIcon,
                    PlaceKind.Bank => _bankIcon,
                    PlaceKind.Materials => _bagIcon,
                    _ => _inventoryIcon,
                };
                AddPlace(Key(place), place.Name, icon, actions);
            }
        }

        /// <summary>The places as the window lists them: the bank, material storage, shared slots, then each character.</summary>
        private static IEnumerable<Place> Ordered(CleanupResult result) =>
            (result?.Account.Places ?? Enumerable.Empty<Place>()).OrderBy(p => Rank(p.Kind));

        private static int Rank(PlaceKind kind) => kind switch
        {
            PlaceKind.Bank => 0,
            PlaceKind.Materials => 1,
            PlaceKind.SharedSlots => 2,
            _ => 3,
        };

        private MenuItem AddPlace(string key, string name, AsyncTexture2D icon, int actions)
        {
            var item = _places.AddMenuItem(actions > 0 ? $"{name} ({actions})" : name, icon);
            item.BasicTooltipText = actions > 0 ? $"{actions} {(actions == 1 ? "item" : "items")} to do something with." : null;
            item.Click += (_, __) =>
            {
                _selected = key;
                _highlight = null;
                ShowSelected();
            };
            // The Search stays chosen while a saved search is shown.
            if (key == _selected || key == SearchKey && IsSearch) item.Select();
            return item;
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
            _searchView = null;
            if (IsSearch)
            {
                ShowSearch();
                if (scroll > 0) _content.VerticalScrollOffset = scroll;
                return;
            }
            SetSearchText(null);
            var result = Result;
            if (result == null) return;
            var place = result.Account.Places.FirstOrDefault(p => Key(p) == _selected);
            if (place == null) _selected = Walkthrough;

            var shownCounts = (place == null ? WalkthroughSlots(result) : place.Slots.Where(Advices.Marked))
                .GroupBy(s => s.Verdict.Advice).ToDictionary(g => g.Key, g => g.Count());
            _chips.Counts = shownCounts;

            if (place == null) BuildWalkthrough(result);
            else BuildPlace(place);
            if (_highlight == null && scroll > 0) _content.VerticalScrollOffset = scroll;
        }

        private void BuildPlace(Place place)
        {
            int width = _content.ContentRegion.Width - 20;
            // A character's bags, as the game's inventory: each under its heading, or every slot in one run; or only
            // the slots with an item.
            var view = place.Kind == PlaceKind.Character ? _host.BagView : BagView.ShowBags;
            if (place.Kind == PlaceKind.Character) BuildViewChoice(place, view, width);
            var sections = view != BagView.Collapsed ? place.Sections
                : place.Sections.Select(s => new Section { Place = s.Place, Title = s.Title, IconItemId = s.IconItemId, Slots = s.Slots.Where(slot => !slot.IsEmpty).ToList() });
            var grids = new List<SlotGrid> { new SlotGrid(this, sections) { Parent = _content, Width = width, Highlight = _highlight, ShowHeadings = view == BagView.ShowBags } };
            // Under a character's bags, what it wears now and its bags, as the game's Equipment panel groups them.
            if (place.Kind == PlaceKind.Character && EquippedSections(place) is List<Section> equipped && equipped.Count > 0)
                grids.Add(new SlotGrid(this, equipped) { Parent = _content, Width = width, Highlight = _highlight, ShowHeadings = true, ShowSectionCounts = false });
            foreach (var grid in grids)
                grid.SlotClicked += slot =>
                {
                    var chosen = grid.Highlight == slot ? null : slot;
                    foreach (var other in grids) other.Highlight = chosen;
                };
            if (_highlight != null)
                foreach (var grid in grids)
                {
                    var bounds = grid.BoundsOf(_highlight);
                    if (bounds == Rectangle.Empty) continue;
                    _content.VerticalScrollOffset = Math.Max(0, grid.Top + bounds.Y - 60);
                    break;
                }
        }

        /// <summary>
        /// A character's equipped gear (worn now, in the game's slot order) and bags, under headings by kind: "Equipped
        /// Armor", …, "Equipped Bags". Made for the view only: the slots keep their own section.
        /// </summary>
        private static List<Section> EquippedSections(Place place)
        {
            if (place.Equipment == null) return null;
            var sections = new List<Section>();
            var gear = place.Equipment.Slots.Where(s => !s.IsEmpty && s.EquipSlot != null && s.EquippedNow).ToList();
            foreach (string group in EquipSlots.Groups)
            {
                var slots = gear.Where(s => EquipSlots.GroupOf(s.EquipSlot) == group).OrderBy(s => EquipSlots.Order(s.EquipSlot)).ToList();
                if (slots.Count > 0) sections.Add(new Section { Place = place.Equipment, Title = $"Equipped {group}", Slots = slots });
            }
            var bags = place.Equipment.Sections.FirstOrDefault(s => s.Title == Section.EquippedBags);
            if (bags != null && bags.Slots.Count > 0) sections.Add(new Section { Place = place.Equipment, Title = Section.EquippedBags, Slots = bags.Slots.ToList() });
            return sections;
        }

        private static readonly Dictionary<BagView, string> ViewLabels = new Dictionary<BagView, string>
        {
            [BagView.ShowBags] = "Show Bags",
            [BagView.NoBags] = "No Bags",
            [BagView.Collapsed] = "Collapsed",
        };

        /// <summary>The View dropdown at the top of a character's view.</summary>
        private void BuildViewChoice(Place place, BagView view, int width)
        {
            var row = new Panel { Parent = _content, Width = width, Height = 30 };
            _ = new Label
            {
                Parent = row, Location = new Point(0, 0), Size = new Point(60, 30), Text = "View:",
                Font = GameService.Content.DefaultFont16, VerticalAlignment = VerticalAlignment.Middle,
            };
            var dropdown = new ScrollingDropdown
            {
                Parent = row, Location = new Point(64, 3), Width = 160,
                BasicTooltipText = "Show Bags: each bag under its heading, as the game's Show Bags does. No Bags: every slot in one run, as the game shows them with bags hidden. Collapsed: only the slots with an item, no empty ones.",
            };
            foreach (string label in ViewLabels.Values) dropdown.Items.Add(label);
            dropdown.SelectedItem = ViewLabels[view];
            dropdown.ValueChanged += (_, e) =>
            {
                var chosen = ViewLabels.FirstOrDefault(v => v.Value == e.CurrentValue).Key;
                if (chosen == _host.BagView) return;
                _host.BagView = chosen;
                // Rebuilt after the dropdown's own event is done, as the rebuild disposes it.
                GameService.Overlay.QueueMainThreadUpdate(_ => { if (_selected == Key(place)) ShowSelected(); });
            };
        }

        /// <summary>The slots the walkthrough lists: those to do something with, in the chosen place or everywhere.</summary>
        private IEnumerable<Slot> WalkthroughSlots(CleanupResult result)
        {
            var place = _walkthroughPlace == null ? null : result.Account.Places.FirstOrDefault(p => Key(p) == _walkthroughPlace);
            if (place == null) _walkthroughPlace = null;
            return (place == null ? result.Account.AllSlots : place.Slots)
                .Where(s => s.Verdict != null && Advices.IsAction(s.Verdict.Advice)
                            && (s.Place.Kind != PlaceKind.Materials || s.Verdict.Advice == AdviceKind.Refine));
        }

        private const string AllPlaces = "All Characters";

        /// <summary>The dropdown at the walkthrough's top: all characters, or one character or other place.</summary>
        private void BuildPlaceChoice(CleanupResult result, int width)
        {
            var row = new Panel { Parent = _content, Width = width, Height = 30 };
            _ = new Label
            {
                Parent = row, Location = new Point(0, 0), Size = new Point(60, 30), Text = "Show:",
                Font = GameService.Content.DefaultFont16, VerticalAlignment = VerticalAlignment.Middle,
            };
            var dropdown = new ScrollingDropdown
            {
                Parent = row, Location = new Point(64, 3), Width = 260,
                BasicTooltipText = "Show the steps for every character, the shared slots, the bank and material storage, or for one of them.",
            };
            var keys = new Dictionary<string, string> { [AllPlaces] = null };
            dropdown.Items.Add(AllPlaces);
            foreach (var place in Ordered(result))
            {
                if (keys.ContainsKey(place.Name)) continue;
                keys[place.Name] = Key(place);
                dropdown.Items.Add(place.Name);
            }
            dropdown.SelectedItem = keys.FirstOrDefault(k => k.Value == _walkthroughPlace).Key ?? AllPlaces;
            dropdown.ValueChanged += (_, e) =>
            {
                if (!keys.TryGetValue(e.CurrentValue ?? "", out string key) || key == _walkthroughPlace) return;
                _walkthroughPlace = key;
                // Rebuilt after the dropdown's own event is done, as the rebuild disposes it.
                GameService.Overlay.QueueMainThreadUpdate(_ => { if (_selected == Walkthrough) ShowSelected(); });
            };
        }

        private void BuildWalkthrough(CleanupResult result)
        {
            int width = _content.ContentRegion.Width - 20;
            int step = 0;
            BuildPlaceChoice(result, width);
            var all = WalkthroughSlots(result).ToList();
            foreach (var advice in Advices.Actions)
            {
                var slots = all.Where(s => s.Verdict.Advice == advice).ToList();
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
                var groups = slots.GroupBy(s => s.Place).OrderBy(g => Rank(g.Key.Kind)).Select(g => new Section { Place = g.Key, Title = g.Key.Name, Slots = g.ToList() });
                var grid = new SlotGrid(this, groups) { Parent = card, Width = width - 24, ShowSectionCounts = false };
                grid.SlotClicked += GoTo;
            }

            if (step == 0)
                _ = new Label
                {
                    Parent = _content, Width = width, AutoSizeHeight = true, WrapText = true, Font = GameService.Content.DefaultFont16,
                    Text = _walkthroughPlace == null ? "Nothing to do: everything is where it should be." : "Nothing to do here: everything is where it should be.",
                };
        }

        // ---- Search ----

        private const string PlacePlaceholder = "Search items (Enter: everywhere)";

        private bool IsSearch => _selected == SearchKey || _selected.StartsWith(SavedPrefix, StringComparison.Ordinal);

        public SavedSearch Saved => _selected.StartsWith(SavedPrefix, StringComparison.Ordinal) ? _host.SavedSearches.Find(_selected.Substring(SavedPrefix.Length)) : null;

        public SearchQuery Query => Saved?.Query ?? _query;

        public SearchOptions SearchOptions => _host.SearchOptions;

        public ExternalLinks Links => _host.Links;

        private void ShowSearch()
        {
            if (_selected != SearchKey && Saved == null) _selected = SearchKey; // removed meanwhile
            SetSearchText(Query.Text);
            _searchView = new SearchView(this, _content, _content.ContentRegion.Width - 20);
        }

        /// <summary>Puts a search's text in the box (null: leaves the box as it is), and its placeholder for the view shown.</summary>
        private void SetSearchText(string text)
        {
            _search.PlaceholderText = IsSearch ? "Name, id or chat code" : PlacePlaceholder;
            if (text == null || (_search.Text ?? "") == text) return;
            _settingText = true;
            try { _search.Text = text; }
            finally { _settingText = false; }
        }

        private void Search_TextChanged(object sender, EventArgs e)
        {
            if (_settingText) return;
            if (!IsSearch)
            {
                _content?.Invalidate();
                return;
            }
            Query.Text = _search.Text ?? "";
            QueueSearch();
        }

        /// <summary>Enter in a place's view searches everywhere for the text.</summary>
        private void Search_EnterPressed(object sender, EventArgs e)
        {
            string text = _search.Text?.Trim();
            if (IsSearch || string.IsNullOrEmpty(text)) return;
            GameService.Overlay.QueueMainThreadUpdate(_ => OpenSearch(text));
        }

        /// <summary>Runs the search again once this frame, however many keys were typed.</summary>
        private void QueueSearch()
        {
            if (_searchQueued) return;
            _searchQueued = true;
            GameService.Overlay.QueueMainThreadUpdate(_ =>
            {
                _searchQueued = false;
                if (ModuleLifetime.Ended) return;
                if (Saved is SavedSearch saved) _host.SavedSearches.Update(saved);
                _searchView?.Refresh();
            });
        }

        public bool AdviceShown(Slot slot) => !_hidden.Contains(Advices.Of(slot));

        public void QueryChanged()
        {
            if (Saved is SavedSearch saved) _host.SavedSearches.Update(saved);
        }

        public void ToggleSaved()
        {
            if (Saved is SavedSearch saved)
            {
                RemoveSaved(saved);
                return;
            }
            if (_query.IsEmpty) return;
            var added = _host.SavedSearches.Add(_query);
            _selected = SavedPrefix + added.Id;
            // Rebuilt after the button's own event is done, as the rebuild disposes it.
            GameService.Overlay.QueueMainThreadUpdate(_ => Rebuild());
        }

        public IReadOnlyList<SavedSearch> SavedSearches => _host.SavedSearches.All;

        public AsyncTexture2D SearchIconOf(SavedSearch saved) =>
            saved == null ? _searchIcon : saved.IconItemId > 0 ? _host.IconOf(saved.IconItemId) : _savedIcon;

        public void ShowSearch(SavedSearch saved)
        {
            _selected = saved == null ? SearchKey : SavedPrefix + saved.Id;
            _highlight = null;
            // Shown after the click's own event is done, as showing it disposes the control clicked.
            GameService.Overlay.QueueMainThreadUpdate(_ => { if (!ModuleLifetime.Ended) ShowSelected(); });
        }

        /// <summary>Takes a saved search out of the list; if it was shown, it stays shown as the unsaved search.</summary>
        public void RemoveSaved(SavedSearch saved)
        {
            bool shown = Saved == saved;
            _host.SavedSearches.Remove(saved);
            if (shown)
            {
                _query = saved.Query.Clone();
                _selected = SearchKey;
            }
            GameService.Overlay.QueueMainThreadUpdate(_ => Rebuild());
        }

        public void SetSavedIcon(int itemId)
        {
            if (!(Saved is SavedSearch saved)) return;
            saved.IconItemId = itemId;
            _host.SavedSearches.Update(saved);
        }

        public void SetCounts(Dictionary<AdviceKind, int> counts) => _chips.Counts = counts;

        // A saved search was added, removed, renamed or given an icon: the Search's dropdown of saved searches is filled again, the rest left as it is.
        private void SavedSearches_Changed() => GameService.Overlay.QueueMainThreadUpdate(_ =>
        {
            if (!ModuleLifetime.Ended && _window.Visible) _searchView?.SavedChanged();
        });

        /// <summary>Shows the slot in its place's view, framed.</summary>
        public void GoTo(Slot slot)
        {
            // Equipped gear is shown under its character's bags.
            _selected = slot.Place.Kind == PlaceKind.Equipment ? Key(new Place { Kind = PlaceKind.Character, Name = slot.Place.Name }) : Key(slot.Place);
            _highlight = slot;
            Rebuild();
        }

        // ---- IGridHost ----

        public Tooltip TooltipFor(Slot slot) => ItemTooltip.Create(slot, Result, IconOf);

        public AsyncTexture2D IconOf(int itemId) => _host.IconOf(itemId);

        public Overlay.MarkerStyle MarkerStyle => _host.WindowMarkerStyle;

        public bool Shown(Slot slot)
        {
            if (_hidden.Contains(Advices.Of(slot))) return false;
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
            // The websites from external-links.json, in every view's menu.
            foreach (var link in Links.All)
                yield return Add(link.Name, () => ExternalLinks.Open(link, item), "Open the item on this website. Edit the list in external-links.json in the module's folder.");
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
            _host.Loader.StatusChanged -= Loader_StatusChanged;
            _host.Loader.ResultChanged -= Loader_ResultChanged;
            _host.Overrides.Changed -= OnOverridesChanged;
            _host.SavedSearches.Changed -= SavedSearches_Changed;
            _window.Dispose();
        }
    }

    /// <summary>
    /// A chip for each advice, in its colour with how many slots have it; clicking one shows only the chosen advice
    /// (several can be chosen), and clicking all of them off shows everything again.
    /// </summary>
    internal sealed class AdviceChips : Control
    {
        public const int ChipHeight = 22;
        private const int Gap = 6, RowGap = 4;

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
            foreach (var advice in Advices.All.Where(_counts.ContainsKey))
            {
                string text = $"{Advices.Label(advice)} {_counts[advice]}";
                int width = (int)font.MeasureString(text).Width + 16;
                if (x > 0 && x + width > Width) { x = 0; y += ChipHeight + RowGap; }
                _chips.Add((new Rectangle(x, y, width, ChipHeight), advice));
                x += width + Gap;
            }
            // Only as tall as its rows, one when there are none ("Nothing to do here.").
            Height = y + ChipHeight;
        }

        private void Apply()
        {
            _hidden.Clear();
            if (_chosen.Count == 0) return;
            foreach (var advice in Advices.All) if (!_chosen.Contains(advice)) _hidden.Add(advice);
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
