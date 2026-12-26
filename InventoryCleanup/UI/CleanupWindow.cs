using System;
using System.Collections.Generic;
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
        /// <summary>How big item icons are in the window, in pixels (Item Icon Size).</summary>
        int IconSize { get; }
        /// <summary>The advice whose Search results get no marker.</summary>
        AdviceSet SearchHiddenMarks { get; }
        /// <summary>Whether a Search result's tooltip says what to do with it and why.</summary>
        bool SearchShowsAdvice { get; }
        /// <summary>How a character's bags are laid out: each under its heading, all in one run, or only the slots with an item.</summary>
        BagView BagView { get; set; }
        /// <summary>How the bank is laid out: each tab under its heading, all in one run, or only the slots with an item.</summary>
        BankView BankView { get; set; }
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
        private const string TradingPostKey = "\u0001tradingpost"; // the Trading Post's: buy orders, sell orders and the delivery box
        private const int SideWidth = 200;
        // The top bar: the search box and its buttons, the status line under them, and the gaps between.
        private const int SearchBoxWidth = 240, ClearWidth = 70, RefreshWidth = 110, SettingsWidth = 90, BarGap = 5, RowGap = 4;
        private const int ButtonRowHeight = 32;
        // A highlighted slot is scrolled to this far below the view's top, so its heading shows.
        private const int HighlightMargin = 60;
        // A copy's "Copied" stays on the status line this long.
        private static readonly TimeSpan CopiedFor = TimeSpan.FromSeconds(3);

        private readonly ICleanupHost _host;
        private readonly StandardWindow _window;
        private readonly Menu _places;
        private readonly TextBox _search;
        private readonly StandardButton _refresh;
        private readonly Label _status;
        private readonly AdviceChips _chips;
        private readonly Panel _view;
        private readonly HashSet<AdviceKind> _hidden = new HashSet<AdviceKind>();
        // The walkthrough's steps marked done, for this session: by what it showed (a place's key, or null for all) and the advice.
        private readonly HashSet<(string place, AdviceKind advice)> _done = new HashSet<(string, AdviceKind)>();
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
        // The game's coin stack, for the Trading Post.
        private readonly AsyncTexture2D _tradingPostIcon;
        // The unsaved search.
        private SearchQuery _query;
        // While a saved search is shown, a copy of its query, so changing it doesn't change the saved one: the first
        // change makes it the unsaved search (EditedFrom).
        private SearchQuery _savedCopy;
        private SavedSearch _editedFrom;
        // Where the Search was scrolled to, kept while another view is shown.
        private int _searchScroll;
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
            Texture2D walkthroughIcon, Texture2D sharedSlotsIcon, Texture2D bankIcon, Texture2D tradingPostIcon)
        {
            _host = host;
            _searchIcon = searchIcon;
            _savedIcon = savedIcon;
            _inventoryIcon = inventoryIcon;
            _bagIcon = bagIcon;
            _walkthroughIcon = walkthroughIcon;
            _sharedSlotsIcon = sharedSlotsIcon;
            _bankIcon = bankIcon;
            _tradingPostIcon = tradingPostIcon;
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
            _search = new TextBox { Parent = _window, Location = new Point(left, 2), Width = SearchBoxWidth, PlaceholderText = PlacePlaceholder };
            _search.TextChanged += Search_TextChanged;
            _search.EnterPressed += Search_EnterPressed;
            var clear = new StandardButton
            {
                Parent = _window, Location = new Point(_search.Right + BarGap, 0), Width = ClearWidth, Text = "Clear",
                BasicTooltipText = "Empty the search box.",
            };
            clear.Click += (_, __) =>
            {
                _search.Text = "";
                _search.Focused = true;
            };
            // Greyed out while a load runs (see Loader_StatusChanged), when pressing it would do nothing.
            _refresh = new StandardButton
            {
                Parent = _window, Location = new Point(clear.Right + BarGap, 0), Width = RefreshWidth, Text = "Refresh",
                BasicTooltipText = "Read your bags, bank and material storage again. The GW2 API updates them every few minutes, so very recent changes may not show yet. At character select, only the advice and prices of your saved items are refreshed.",
                Enabled = !_host.Loader.Loading,
            };
            _refresh.Click += (_, __) =>
            {
                if (_host.Loader.Loading) return;
                if (!_host.Loader.CanRead && Result != null)
                    Notify.Warning("Inventory Cleanup", "Refreshing advice only. Your items can't be read until you're in game.");
                _ = _host.Loader.RefreshAsync();
            };
            var settings = new StandardButton
            {
                Parent = _window, Location = new Point(_refresh.Right + BarGap, 0), Width = SettingsWidth, Text = "Settings",
                BasicTooltipText = "Open Inventory Cleanup's settings: Display in Inventory, prices, and the items you chose to keep.",
            };
            settings.Click += (_, __) => _host.OpenSettings();
            // A line of its own under the search box and buttons, as tall as its text needs (see LayOut).
            _status = new Label
            {
                Parent = _window, Location = new Point(left, ButtonRowHeight + 2), Size = new Point(width, 16),
                Font = GameService.Content.DefaultFont14, WrapText = true, TextColor = Color.LightGray, VerticalAlignment = VerticalAlignment.Top,
            };
            // As tall as its rows of chips (see AdviceChips.Layout); the view below follows it.
            _chips = new AdviceChips(_hidden) { Parent = _window, Location = new Point(left, _status.Bottom + RowGap), Size = new Point(width, AdviceChips.ChipHeight) };
            _chips.Changed += () =>
            {
                if (IsSearch) QueueSearch();
                // The walkthrough leaves out the steps of advice not shown.
                else if (_selected == Walkthrough) UiParts.Later(ShowSelected);
                else _content?.Invalidate();
            };
            _view = new Panel { Parent = _window, Location = new Point(left, _chips.Bottom + RowGap), Size = new Point(width, area.Height - _chips.Bottom - RowGap) };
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

        /// <summary>
        /// Opens the window (never closes it) at a place: a character's by <paramref name="name"/>, else the first of
        /// <paramref name="kind"/>. With no such place yet (nothing loaded), it opens at what it showed last.
        /// </summary>
        public void OpenAt(PlaceKind kind, string name)
        {
            var place = Result?.Account.Places.FirstOrDefault(p => p.Kind == kind && (kind != PlaceKind.Character || p.Name == name));
            if (place != null)
            {
                _selected = Key(place);
                _highlight = null;
            }
            if (_window.Visible) Rebuild();
            else Open();
        }

        /// <summary>Shows the Search (the one last shown, saved or not), with the cursor in the search box, its text selected.</summary>
        public void OpenSearch(string text = null)
        {
            if (!IsSearch || text != null)
            {
                _selected = SearchKey;
                _savedCopy = null;
            }
            if (text != null)
            {
                _query.Text = text;
                _searchScroll = 0;
            }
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
            _host.Links.CheckFile();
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
            _refresh.Enabled = !_host.Loader.Loading;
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
            if (result?.AdvisedUtc is DateTime advised)
                return $"Warning: your items may be out of date. They were read {result.Account.LoadedUtc.ToLocalTime():g} and can't be read again until you're in game with an API key. "
                       + (!string.IsNullOrEmpty(status) ? status : $"Advice and prices refreshed {Ago(advised)}. {string.Join(" ", result.Problems)}");
            if (result?.FromCache == true)
                return $"Saved list from {result.Account.LoadedUtc.ToLocalTime():g}{(result.HasAdvice ? ", with its advice" : ", no advice yet")}. "
                       + (!string.IsNullOrEmpty(status) ? status : loader.Loading ? "Reading your items again…" : "Refresh to read your items again.");
            if (!string.IsNullOrEmpty(status)) return status;
            if (result == null)
                return loader.Loading || loader.CanRead ? "Loading…" : CleanupLoader.CantReadText;
            return $"Read {Ago(result.Account.LoadedUtc)}. {string.Join(" ", result.Problems)}";
        }

        /// <summary>
        /// Puts the status line's text up, as many lines as it needs (each whole, none cut off), and moves the chips and
        /// the view below it.
        /// </summary>
        private void SetStatus(string text)
        {
            _statusAt = DateTime.UtcNow;
            _status.TextColor = Result?.AdvisedUtc != null ? Color.Orange : Color.LightGray;
            if (text == _status.Text) return;
            var font = _status.Font;
            int lines = Math.Max(1, LinesControl.Wrap(text, font, _status.Width - 4).Count);
            int height = lines * font.LineHeight + 2;
            _status.Text = text;
            _status.BasicTooltipText = text;
            if (_status.Height == height) return;
            _status.Height = height;
            _chips.Top = _status.Bottom + RowGap;
            PlaceView();
        }

        /// <summary>Puts the view right below the chips, filling the rest of the window.</summary>
        private void PlaceView()
        {
            int top = _chips.Bottom + RowGap;
            if (_view.Top == top) return;
            _view.Top = top;
            _view.Height = _window.ContentRegion.Height - top;
            if (_content != null) _content.Size = _view.Size;
        }

        private void BuildPlaces(CleanupResult result)
        {
            foreach (var child in _places.Children.ToArray()) child.Dispose();
            // The Search first (its saved searches are in its view), then the walkthrough, the Trading Post and the places.
            var search = AddPlace(SearchKey, "Search", _searchIcon, 0);
            search.BasicTooltipText = "Find items anywhere on your account: bags, equipped gear, bank, material storage, Legendary Armory and the Trading Post.";
            AddPlace(Walkthrough, "Walkthrough", _walkthroughIcon, result == null ? 0 : result.Counts().Where(c => Advices.IsAction(c.Key)).Sum(c => c.Value));
            // Nothing there is advised on, so it never has a count.
            if (result != null)
                AddPlace(TradingPostKey, "Trading Post", _tradingPostIcon, 0).BasicTooltipText = "The items waiting to be picked up, and your buy and sell orders.";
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
            // Rebuilt as the data loads and changes: the same place keeps where it was scrolled to, and the Search
            // where it was when another view was shown (an item clicked to see it in its place, say).
            bool wasSearch = _shownKey != null && (_shownKey == SearchKey || _shownKey.StartsWith(SavedPrefix, StringComparison.Ordinal));
            if (_content != null && wasSearch) _searchScroll = _content.VerticalScrollOffset;
            int scroll = _content != null && _shownKey == _selected ? _content.VerticalScrollOffset : IsSearch ? _searchScroll : 0;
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
            if (_selected == TradingPostKey)
            {
                _chips.Counts = null;
                BuildTradingPost(result);
                if (_highlight == null && scroll > 0) _content.VerticalScrollOffset = scroll;
                return;
            }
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
            // A character's bags, as the game's inventory, and the bank's tabs: each under its heading, or every slot in
            // one run; or only the slots with an item.
            var view = BagView.ShowBags;
            if (place.Kind == PlaceKind.Character)
            {
                view = _host.BagView;
                BuildViewChoice(place, view, v => _host.BagView = v,
                    "Show Bags: each bag under its heading, as the game's Show Bags does. No Bags: every slot in one run, as the game shows them with bags hidden. Collapsed: only the slots with an item, no empty ones.");
            }
            else if (place.Kind == PlaceKind.Bank)
            {
                view = _host.BankView switch { BankView.NoTabs => BagView.NoBags, BankView.Collapsed => BagView.Collapsed, _ => BagView.ShowBags };
                BuildViewChoice(place, _host.BankView, v => _host.BankView = v,
                    "Show Tabs: each bank tab under its heading. No Tabs: every slot in one run. Collapsed: only the slots with an item, no empty ones.");
            }
            var sections = view != BagView.Collapsed ? place.Sections
                : place.Sections.Select(s => new Section { Place = s.Place, Title = s.Title, IconItemId = s.IconItemId, Slots = s.Slots.Where(slot => !slot.IsEmpty).ToList() });
            var grids = new List<SlotGrid> { new SlotGrid(this, sections) { Parent = _content, Width = width, Highlight = _highlight, ShowHeadings = view == BagView.ShowBags } };
            // Under a character's bags, what it wears now and its bags, as the game's Equipment panel groups them.
            if (place.Kind == PlaceKind.Character && EquippedSections(place) is List<Section> equipped && equipped.Count > 0)
                grids.Add(new SlotGrid(this, equipped) { Parent = _content, Width = width, Highlight = _highlight, ShowHeadings = true, ShowSectionCounts = false });
            Highlightable(grids);
        }

        /// <summary>Clicking a slot frames it (again to unframe it); the slot to show is framed and scrolled to.</summary>
        private void Highlightable(List<SlotGrid> grids)
        {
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
                    _content.VerticalScrollOffset = Math.Max(0, grid.Top + bounds.Y - HighlightMargin);
                    break;
                }
        }

        /// <summary>
        /// The Trading Post: the items waiting in the delivery box, buy orders and sell orders, each under its heading with
        /// how many there are and what they're worth.
        /// </summary>
        private void BuildTradingPost(CleanupResult result)
        {
            int width = _content.ContentRegion.Width - 20;
            var account = result.Account;
            if (!account.HasTradingPost)
            {
                _ = new Label
                {
                    Parent = _content, Width = width, AutoSizeHeight = true, WrapText = true, Font = GameService.Content.DefaultFont16,
                    Text = "Add the tradingpost permission to your API key in Blish HUD's settings to see your orders and the items waiting to be picked up.",
                };
                return;
            }
            var sections = new List<Section>();
            foreach (var (kind, title) in TradingPostSections)
            {
                var place = account.Extra.FirstOrDefault(p => p.Kind == kind);
                var slots = place?.Slots.ToList() ?? new List<Slot>();
                sections.Add(new Section { Place = place ?? new Place { Kind = kind, Name = title }, Title = TradingPostHeading(account, kind, title, place, slots), Slots = slots });
            }
            var grid = new SlotGrid(this, sections) { Parent = _content, Width = width, Highlight = _highlight, ShowSectionCounts = false };
            Highlightable(new List<SlotGrid> { grid });
        }

        private static readonly (PlaceKind kind, string title)[] TradingPostSections =
        {
            (PlaceKind.TradingPostDelivery, "Items Waiting"), (PlaceKind.BuyOrders, "Buy Orders"), (PlaceKind.SellOrders, "Sell Orders"),
        };

        /// <summary>"Buy Orders: 3 orders, 250 items, 12g 40s in all"; "Items Waiting: 2 items, and 1g 5s to collect".</summary>
        private static string TradingPostHeading(AccountSnapshot account, PlaceKind kind, string title, Place place, List<Slot> slots)
        {
            if (place == null) return $"{title}: couldn't be read";
            long items = slots.Sum(s => (long)s.Count);
            string coins = kind == PlaceKind.TradingPostDelivery && account.DeliveryCoins > 0 ? $"{Advices.Coins(account.DeliveryCoins)} to collect" : null;
            if (slots.Count == 0) return coins != null ? $"{title}: {coins}" : $"{title}: none";
            string heading;
            if (kind == PlaceKind.TradingPostDelivery) heading = $"{title}: {items:N0} {(items == 1 ? "item" : "items")}";
            else
            {
                long value = slots.Sum(s => (long)s.Count * (s.Price ?? 0));
                heading = $"{title}: {slots.Count:N0} {(slots.Count == 1 ? "order" : "orders")}";
                if (items != slots.Count) heading += $", {items:N0} items";
                if (value > 0) heading += $", {Advices.Coins((int)Math.Min(int.MaxValue, value))} in all";
            }
            return coins != null ? $"{heading}, and {coins}" : heading;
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

        /// <summary>The View dropdown at the top of a character's or the bank's view, its entries the setting's own labels.</summary>
        private void BuildViewChoice<T>(Place place, T view, Action<T> choose, string tooltip) where T : struct, Enum
        {
            int width = _content.ContentRegion.Width - 20;
            var views = Enum.GetValues(typeof(T)).Cast<T>().ToList();
            var dropdown = UiParts.LabelledDropdown(_content, "View:", width, ViewChoiceWidth, tooltip);
            foreach (var each in views) dropdown.Items.Add(ItemSearch.Describe(each));
            dropdown.SelectedItem = ItemSearch.Describe(view);
            dropdown.ValueChanged += (_, e) =>
            {
                var chosen = views.FirstOrDefault(v => ItemSearch.Describe(v) == e.CurrentValue);
                if (chosen.Equals(view)) return;
                choose(chosen);
                // Rebuilt after the dropdown's own event is done, as the rebuild disposes it.
                UiParts.Later(() => { if (_selected == Key(place)) ShowSelected(); });
            };
        }

        private const int ViewChoiceWidth = 160, PlaceChoiceWidth = 260;

        /// <summary>The slots the walkthrough lists: those to do something with, in the chosen place or everywhere.</summary>
        private IEnumerable<Slot> WalkthroughSlots(CleanupResult result)
        {
            var place = _walkthroughPlace == null ? null : result.Account.Places.FirstOrDefault(p => Key(p) == _walkthroughPlace);
            if (place == null) _walkthroughPlace = null;
            return (place == null ? result.Account.AllSlots : place.Slots)
                .Where(s => s.Verdict != null && Advices.IsAction(s.Verdict.Advice)
                            && (s.Place.Kind != PlaceKind.Materials || s.Verdict.Advice == AdviceKind.Refine));
        }

        private const string AllPlaces = "Everywhere";

        /// <summary>The dropdown at the walkthrough's top: everywhere, or one character or other place.</summary>
        private void BuildPlaceChoice(CleanupResult result, int width)
        {
            var dropdown = UiParts.LabelledDropdown(_content, "Show:", width, PlaceChoiceWidth,
                "Show the steps for every character, the shared slots, the bank and material storage, or for one of them.");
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
                UiParts.Later(() => { if (_selected == Walkthrough) ShowSelected(); });
            };
        }

        private void BuildWalkthrough(CleanupResult result)
        {
            int width = _content.ContentRegion.Width - 20;
            int step = 0;
            BuildPlaceChoice(result, width);
            if (_done.Any(d => d.place == _walkthroughPlace))
            {
                var undo = new StandardButton
                {
                    Parent = _content, Width = UndoWidth, Text = "Undo Done",
                    BasicTooltipText = "Show every step again that you marked done here.",
                };
                undo.Click += (_, __) =>
                {
                    _done.RemoveWhere(d => d.place == _walkthroughPlace);
                    UiParts.Later(ShowSelected);
                };
            }
            var all = WalkthroughSlots(result).ToList();
            foreach (var advice in Advices.Actions)
            {
                // A chip clicked off leaves its step out.
                if (_hidden.Contains(advice)) continue;
                var slots = all.Where(s => s.Verdict.Advice == advice).ToList();
                if (slots.Count == 0) continue;
                step++;
                var doneKey = (_walkthroughPlace, advice);
                bool done = _done.Contains(doneKey);

                var card = new FlowPanel
                {
                    Parent = _content, Width = width, HeightSizingMode = SizingMode.AutoSize, ShowBorder = true,
                    FlowDirection = ControlFlowDirection.SingleTopToBottom, OuterControlPadding = new Vector2(10, 8), ControlPadding = new Vector2(0, 6),
                };
                int inner = width - CardInset;
                var header = new Panel { Parent = card, Width = inner, Height = CardHeaderHeight };
                long value = slots.Sum(s => (long)s.Count * StepValue(advice, s.Verdict));
                _ = new Label
                {
                    Parent = header, Location = Point.Zero, Size = new Point(width - CardTitleRoom, CardHeaderHeight), Font = GameService.Content.DefaultFont18,
                    TextColor = Advices.ColorOf(advice),
                    Text = $"{step}. {Advices.Label(advice)}: {slots.Count} {(slots.Count == 1 ? "slot" : "slots")}"
                           + (value > 0 ? $", about {Advices.Coins((int)Math.Min(int.MaxValue, value))}" : ""),
                };
                var tick = new Checkbox { Parent = header, Location = new Point(width - CardDoneRoom, 5), Text = "Done", Checked = done };
                tick.CheckedChanged += (_, e) =>
                {
                    if (e.Checked) _done.Add(doneKey);
                    else _done.Remove(doneKey);
                    // After the tick's own event: the rebuild disposes it.
                    UiParts.Later(ShowSelected);
                };
                if (done) continue;

                _ = new LinesControl(new[] { new Line { Text = Advices.Instruction(advice), Color = Color.LightGray } }, inner) { Parent = card };
                var groups = slots.GroupBy(s => s.Place).OrderBy(g => Rank(g.Key.Kind)).Select(g => new Section { Place = g.Key, Title = g.Key.Name, Slots = g.ToList() });
                var grid = new SlotGrid(this, groups) { Parent = card, Width = inner, ShowSectionCounts = false };
                // After the click: showing the place disposes this grid.
                grid.SlotClicked += slot => UiParts.Later(() => GoTo(slot));
            }

            if (step == 0)
                _ = new Label
                {
                    Parent = _content, Width = width, AutoSizeHeight = true, WrapText = true, Font = GameService.Content.DefaultFont16,
                    Text = _walkthroughPlace == null ? "Nothing to do: everything is where it should be." : "Nothing to do here: everything is where it should be.",
                };
        }

        // The walkthrough's cards: the room inside a card's border, its header's height, the title's and Done's room.
        private const int CardInset = 24, CardHeaderHeight = 28, CardTitleRoom = 150, CardDoneRoom = 110, UndoWidth = 160;

        /// <summary>What one of an item gives by the step's advice, in copper, for the card's total; 0 if the step has no price.</summary>
        private static int StepValue(AdviceKind advice, Verdict verdict) => advice switch
        {
            AdviceKind.SellToVendor => verdict.Vendor ?? 0,
            AdviceKind.SellOnTradingPost => verdict.TradingPost ?? 0,
            AdviceKind.Salvage => verdict.SalvageEstimate ?? 0,
            _ => 0,
        };

        // ---- Search ----

        private const string PlacePlaceholder = "Search items (Enter: everywhere)";

        private bool IsSearch => _selected == SearchKey || _selected.StartsWith(SavedPrefix, StringComparison.Ordinal);

        public SavedSearch Saved => _selected.StartsWith(SavedPrefix, StringComparison.Ordinal) ? _host.SavedSearches.Find(_selected.Substring(SavedPrefix.Length)) : null;

        /// <summary>The search shown: the unsaved one, or a copy of the saved one's (see <see cref="QueryChanged"/>).</summary>
        public SearchQuery Query
        {
            get
            {
                var saved = Saved;
                if (saved == null) return _query;
                if (_savedCopy == null) _savedCopy = saved.Query.Clone();
                return _savedCopy;
            }
        }

        public SavedSearch EditedFrom => _editedFrom != null && _host.SavedSearches.All.Contains(_editedFrom) ? _editedFrom : null;

        public bool Loading => _host.Loader.Loading;

        public SearchOptions SearchOptions => _host.SearchOptions;

        public ExternalLinks Links => _host.Links;

        private void ShowSearch()
        {
            if (_selected != SearchKey && Saved == null)
            {
                _selected = SearchKey; // removed meanwhile
                _savedCopy = null;
            }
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
            QueryChanged();
            QueueSearch();
        }

        /// <summary>Enter in a place's view searches everywhere for the text.</summary>
        private void Search_EnterPressed(object sender, EventArgs e)
        {
            string text = _search.Text?.Trim();
            if (IsSearch || string.IsNullOrEmpty(text)) return;
            UiParts.Later(() => OpenSearch(text));
        }

        /// <summary>Runs the search again once this frame, however many keys were typed.</summary>
        private void QueueSearch()
        {
            if (_searchQueued) return;
            _searchQueued = true;
            UiParts.Later(() =>
            {
                _searchQueued = false;
                _searchView?.Refresh();
            });
        }

        public bool AdviceShown(Slot slot) => !_hidden.Contains(Advices.Of(slot));

        /// <summary>
        /// The shown search was changed. A saved one isn't changed by it: its copy becomes the unsaved search, which
        /// Update Saved Search can save over it, and nothing is written while the player types or picks filters.
        /// </summary>
        public void QueryChanged()
        {
            if (!(Saved is SavedSearch saved) || _savedCopy == null) return;
            _query = _savedCopy;
            _savedCopy = null;
            _editedFrom = saved;
            _selected = SearchKey;
            // Its buttons and the Saved Searches dropdown change: rebuilt once the change's own event is done (the
            // filters' dropdowns are in the view); the search box is the window's, so typing carries on.
            UiParts.Later(() => { if (IsSearch) ShowSelected(); });
        }

        public void UpdateSaved()
        {
            if (!(EditedFrom is SavedSearch saved)) return;
            saved.Query = _query.Clone();
            _host.SavedSearches.Update(saved);
            _editedFrom = null;
            _savedCopy = null;
            _selected = SavedPrefix + saved.Id;
            // Rebuilt after the button's own event is done, as the rebuild disposes it.
            UiParts.Later(Rebuild);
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
            _savedCopy = null;
            _editedFrom = null;
            // Rebuilt after the button's own event is done, as the rebuild disposes it.
            UiParts.Later(Rebuild);
        }

        public IReadOnlyList<SavedSearch> SavedSearches => _host.SavedSearches.All;

        public AsyncTexture2D SearchIconOf(SavedSearch saved) =>
            saved == null ? _searchIcon : saved.IconItemId > 0 ? _host.IconOf(saved.IconItemId) : _savedIcon;

        public void ShowSearch(SavedSearch saved)
        {
            _selected = saved == null ? SearchKey : SavedPrefix + saved.Id;
            _savedCopy = null;
            _editedFrom = null;
            _highlight = null;
            _searchScroll = 0;
            // Shown after the click's own event is done, as showing it disposes the control clicked.
            UiParts.Later(ShowSelected);
        }

        /// <summary>Takes a saved search out of the list; if it was shown, it stays shown as the unsaved search.</summary>
        private void RemoveSaved(SavedSearch saved)
        {
            bool shown = Saved == saved;
            _host.SavedSearches.Remove(saved);
            if (shown)
            {
                _query = (_savedCopy ?? saved.Query).Clone();
                _savedCopy = null;
                _selected = SearchKey;
            }
            UiParts.Later(Rebuild);
        }

        public void SetSavedIcon(int itemId)
        {
            if (!(Saved is SavedSearch saved)) return;
            saved.IconItemId = itemId;
            _host.SavedSearches.Update(saved);
        }

        public void SetCounts(Dictionary<AdviceKind, int> counts) => _chips.Counts = counts;

        // A saved search was added, removed, changed or given an icon: the Search's dropdown of saved searches is filled again, the rest left as it is.
        private void SavedSearches_Changed() => UiParts.Later(() =>
        {
            if (_window.Visible) _searchView?.SavedChanged();
        });

        public void Copied(string what) => Flash($"Copied {what}.");

        /// <summary>A short message on the status line, which goes back to the status after <see cref="CopiedFor"/>.</summary>
        private void Flash(string text)
        {
            SetStatus(text);
            _statusAt = DateTime.UtcNow - StatusEvery + CopiedFor;
        }

        /// <summary>Shows the slot in its place's view, framed.</summary>
        public void GoTo(Slot slot)
        {
            // Equipped gear is shown under its character's bags; orders and the delivery box in the Trading Post.
            _selected = slot.Place.Kind == PlaceKind.Equipment ? Key(new Place { Kind = PlaceKind.Character, Name = slot.Place.Name })
                : slot.Place.OnTradingPost ? TradingPostKey : Key(slot.Place);
            _highlight = slot;
            Rebuild();
        }

        // The place views' search box: words in any order, ignoring capitals and accents, or an id or chat code, as the
        // Search matches; worked out again only when the text changes.
        private string _matcherText;
        private Func<int, ItemInfo, bool> _matcher;

        // ---- IGridHost ----

        public Tooltip TooltipFor(Slot slot) => ItemTooltip.Create(slot, Result, IconOf, TradingPostLines(slot));

        /// <summary>An order's or waiting item's tooltip lines: where it is, and an order's price each and in all; null for any other slot.</summary>
        private static List<Line> TradingPostLines(Slot slot)
        {
            if (!slot.Place.OnTradingPost) return null;
            var font = GameService.Content.DefaultFont14;
            string where = slot.Place.Kind switch
            {
                PlaceKind.BuyOrders => "Trading Post, buy order",
                PlaceKind.SellOrders => "Trading Post, sell order",
                _ => "Trading Post, waiting to be picked up",
            };
            var lines = new List<Line> { new Line { Text = where, Font = font, Color = Color.LightGray } };
            if (slot.Price is int price)
            {
                lines.Add(new Line { Text = slot.Place.Kind == PlaceKind.BuyOrders ? "Ordered at, each" : "Listed at, each", Coins = price, Font = font, Color = Color.LightGray });
                if (slot.Count > 1)
                    lines.Add(new Line { Text = $"All {slot.Count:N0}", Coins = (int)Math.Min(int.MaxValue, (long)price * slot.Count), Font = font, Color = Color.LightGray });
            }
            return lines;
        }

        public AsyncTexture2D IconOf(int itemId) => _host.IconOf(itemId);

        public Overlay.MarkerStyle MarkerStyle => _host.WindowMarkerStyle;

        public int IconSize => _host.IconSize;

        public bool ShowsMark(AdviceKind advice) => true;

        public AdviceSet SearchHiddenMarks => _host.SearchHiddenMarks;

        public bool SearchShowsAdvice => _host.SearchShowsAdvice;

        public bool Shown(Slot slot)
        {
            if (_hidden.Contains(Advices.Of(slot))) return false;
            string search = _search.Text?.Trim();
            if (string.IsNullOrEmpty(search)) return true;
            if (search != _matcherText)
            {
                _matcherText = search;
                _matcher = ItemSearch.Matcher(search, _host.SearchOptions.Descriptions);
            }
            return _matcher(slot.ItemId, Result?.Item(slot.ItemId));
        }

        public IEnumerable<ContextMenuStripItem> MenuFor(Slot slot)
        {
            var item = Result?.Item(slot.ItemId);
            if (item == null) yield break;
            var overrides = _host.Overrides;
            bool chosen = overrides.TryGet(item.Id, out var current);
            Func<string, Action, string, ContextMenuStripItem> Add = UiParts.MenuItem;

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
                yield return Add("Copy Chat Link", () => UiParts.Copy(item.ChatLink, () => Copied("its chat link")),
                    "Copy the item's chat link, to paste in chat.");
            yield return Add("Open Wiki", () => OpenWiki(item), "Open the item's page on the official wiki in your browser.");
            // The collections that want it, on the wiki.
            var collections = slot.Verdict?.Collections;
            if (collections != null && collections.Count == 1)
                yield return Add("See Collection", () => OpenCollection(collections[0]), $"Open {collections[0]} on the official wiki in your browser.");
            else if (collections != null && collections.Count > 1)
                yield return new ContextMenuStripItem("See Collection")
                {
                    BasicTooltipText = "Open one of the collections it's part of on the official wiki in your browser.",
                    Submenu = new ContextMenuStrip(() => collections.Select(name => Add(name, () => OpenCollection(name), $"Open {name} on the official wiki in your browser."))),
                };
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
            UiParts.OpenUrl(url);
        }

        /// <summary>A collection's page: the wiki's search goes straight to a page of that name (names may be in another language).</summary>
        private static void OpenCollection(string name) =>
            UiParts.OpenUrl("https://wiki.guildwars2.com/index.php?search=" + Uri.EscapeDataString(name));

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
        // Each chip's place, advice and text, worked out in Layout rather than every frame.
        private readonly List<(Rectangle bounds, AdviceKind advice, string text)> _chips = new List<(Rectangle, AdviceKind, string)>();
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
            var font = GameService.Content.DefaultFont14;
            int x = 0, y = 0;
            foreach (var advice in Advices.All.Where(_counts.ContainsKey))
            {
                string text = $"{Advices.Label(advice)} {_counts[advice]}";
                int width = (int)font.MeasureString(text).Width + 16;
                if (x > 0 && x + width > Width) { x = 0; y += ChipHeight + RowGap; }
                _chips.Add((new Rectangle(x, y, width, ChipHeight), advice, text));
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
            foreach (var (bounds, advice, _) in _chips)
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
            var font = GameService.Content.DefaultFont14;
            var mouse = RelativeMousePosition;
            foreach (var (rect, advice, text) in _chips)
            {
                var color = Advices.ColorOf(advice);
                bool on = _chosen.Count == 0 || _chosen.Contains(advice);
                spriteBatch.DrawOnCtrl(this, pixel, rect, color * (on ? 0.85f : 0.25f));
                if (MouseOver && rect.Contains(mouse)) spriteBatch.DrawOnCtrl(this, pixel, rect, Color.White * 0.2f);
                spriteBatch.DrawStringOnCtrl(this, text, font, rect, on ? Color.Black : Color.White,
                    false, HorizontalAlignment.Center, VerticalAlignment.Middle);
            }
            if (_chips.Count == 0)
                spriteBatch.DrawStringOnCtrl(this, "Nothing to do here.", font, new Rectangle(0, 0, Width, ChipHeight), Color.LightGray,
                    false, HorizontalAlignment.Left, VerticalAlignment.Middle);
        }
    }
}
