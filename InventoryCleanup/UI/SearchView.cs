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
using MonoGame.Extended.BitmapFonts;

namespace Bytex.InventoryCleanup.UI
{
    /// <summary>What the Search view needs from the window.</summary>
    internal interface ISearchHost
    {
        CleanupResult Result { get; }
        AsyncTexture2D IconOf(int itemId);
        Overlay.MarkerStyle MarkerStyle { get; }
        /// <summary>How big item icons are, in pixels (Item Icon Size).</summary>
        int IconSize { get; }
        /// <summary>The advice whose results get no marker.</summary>
        AdviceSet SearchHiddenMarks { get; }
        /// <summary>Whether a result's tooltip says what to do with it and why.</summary>
        bool SearchShowsAdvice { get; }
        SearchOptions SearchOptions { get; }
        /// <summary>The search shown: the unsaved one, or the saved one chosen.</summary>
        SearchQuery Query { get; }
        /// <summary>The saved search chosen in the list; null for the unsaved one.</summary>
        SavedSearch Saved { get; }
        /// <summary>Whether a slot's advice is among those the advice chips show.</summary>
        bool AdviceShown(Slot slot);
        /// <summary>
        /// The query shown was changed (a filter, Group By, Sort): a saved search's becomes an unsaved copy, which
        /// <see cref="UpdateSaved"/> can save over it.
        /// </summary>
        void QueryChanged();
        /// <summary>The saved search the shown unsaved one was made from by changing it, while it's still in the list; else null.</summary>
        SavedSearch EditedFrom { get; }
        /// <summary>Saves the shown search over <see cref="EditedFrom"/>.</summary>
        void UpdateSaved();
        /// <summary>The account is being read (again).</summary>
        bool Loading { get; }
        /// <summary>Says on the status line that something was copied.</summary>
        void Copied(string what);
        /// <summary>Saves the shown search to the list, or removes the chosen saved search.</summary>
        void ToggleSaved();
        /// <summary>The saved searches, in the order saved.</summary>
        IReadOnlyList<SavedSearch> SavedSearches { get; }
        /// <summary>A saved search's icon (its item's, or the magnifier with a heart); the magnifier for null, the unsaved search.</summary>
        AsyncTexture2D SearchIconOf(SavedSearch saved);
        /// <summary>Shows a saved search, or the unsaved one for null.</summary>
        void ShowSearch(SavedSearch saved);
        void SetSavedIcon(int itemId);
        /// <summary>Shows a slot in its place's view.</summary>
        void GoTo(Slot slot);
        IEnumerable<ContextMenuStripItem> MenuFor(Slot slot);
        /// <summary>The advice chips' counts for these results.</summary>
        void SetCounts(Dictionary<AdviceKind, int> counts);
    }

    /// <summary>
    /// The window's Search: filters at the top (type, subtype, rarity, place, binding, grouping and order), then every
    /// matching item on the account, grouped. The text is typed in the window's search box. Built afresh each time
    /// it's shown; its results are rebuilt as the text or a filter changes.
    /// </summary>
    internal sealed class SearchView : IGridHost
    {
        private const string AnyType = "Any Type", AnySubtype = "Any Subtype", AnyRarity = "Any Rarity", Everywhere = "Everywhere";
        private const int MinDropdownWidth = 120, Gap = 6;

        private static readonly Dictionary<SearchGrouping, string> GroupingLabels = new Dictionary<SearchGrouping, string>
        {
            [SearchGrouping.ByPlace] = "Group by Place",
            [SearchGrouping.ByPlaceMerged] = "Group by Place, Merged",
            [SearchGrouping.Merged] = "Merge Everything",
        };

        private readonly ISearchHost _host;
        private readonly FlowPanel _content;
        private readonly int _width;
        private readonly List<Control> _results = new List<Control>();
        private Dropdown _subtype;
        private SavedSearchChoice _savedChoice;
        private StandardButton _save;
        private SearchResults _shown;
        private bool _building;

        public SearchView(ISearchHost host, FlowPanel content, int width)
        {
            _host = host;
            _content = content;
            _width = width;
            BuildFilters();
            Refresh();
        }

        // ---- Filters ----

        private void BuildFilters()
        {
            _building = true;
            var query = _host.Query;
            var result = _host.Result;
            var types = ItemSearch.Types(result, _host.SearchOptions);

            // The saved searches, a dropdown above the filters, once there are any.
            if (_host.SavedSearches.Count > 0) _savedChoice = new SavedSearchChoice(_host, _width) { Parent = _content };

            // Every filter in one run that wraps onto as many rows as it needs, each dropdown as wide as its longest entry.
            var row = new FlowPanel
            {
                Parent = _content, Width = _width, HeightSizingMode = SizingMode.AutoSize,
                FlowDirection = ControlFlowDirection.LeftToRight, ControlPadding = new Vector2(Gap, Gap),
            };
            var type = AddDropdown(row, "Show only items of this type.", new[] { AnyType }.Concat(types.Keys.Select(ItemSearch.Spaced)), query.Type == null ? AnyType : ItemSearch.Spaced(query.Type));
            // As wide as the widest subtype of any type, so it doesn't change size as the type changes.
            _subtype = AddDropdown(row, "Show only items of this kind, within the type chosen.",
                new[] { AnySubtype }.Concat(types.Values.SelectMany(t => t).Select(ItemSearch.Spaced)), AnySubtype);
            FillSubtypes(types, query.Type, query.Subtype);
            var rarity = AddDropdown(row, "Show only items of this rarity.", new[] { AnyRarity }.Concat(ItemSearch.RarityOrder), query.Rarity ?? AnyRarity);
            var places = ItemSearch.PlaceNames(result, _host.SearchOptions);
            if (query.Place != null && !places.Contains(query.Place)) places.Add(query.Place);
            var place = AddDropdown(row, "Show only items in one place: a character (bags and equipment), the bank, the Trading Post…",
                new[] { Everywhere }.Concat(places), query.Place ?? Everywhere);
            var binding = AddDropdown(row, "Show only items bound to the account, bound to a character, or not bound.",
                Enum.GetValues(typeof(BindingFilter)).Cast<BindingFilter>().Select(b => ItemSearch.Describe(b)), ItemSearch.Describe(query.Binding));
            var grouping = AddDropdown(row, "Group by Place: each place's items under its name. Group by Place, Merged: each item once in each place, its stacks added up. Merge Everything: each item once.",
                GroupingLabels.Values, GroupingLabels[query.Grouping]);
            var sort = AddDropdown(row, "The order of the items under each heading. Value: the Trading Post's lowest sell listing before fees (else what a vendor pays), times the count.",
                Enum.GetValues(typeof(SearchSort)).Cast<SearchSort>().Select(s => "Sort by " + ItemSearch.Describe(s)), "Sort by " + ItemSearch.Describe(query.Sort));

            var clear = new StandardButton
            {
                Parent = row, Width = 130, Text = "Clear Filters",
                BasicTooltipText = "Show items of every type, rarity, place and binding again. Group By and Sort stay as they are.",
            };
            var save = _save = new StandardButton
            {
                Parent = row, Width = 180, Text = _host.Saved == null ? "Save Search" : "Remove Saved Search",
                BasicTooltipText = _host.Saved == null
                    ? "Keep this search in Saved Searches at the top, to choose it again from the list. Right-click a result to show the search with its icon."
                    : "Take this search out of Saved Searches.",
            };
            save.Click += (_, __) => _host.ToggleSaved();
            // A saved search changed here became an unsaved copy: this keeps the change in the saved one instead.
            if (_host.EditedFrom is SavedSearch from)
            {
                var update = new StandardButton
                {
                    Parent = row, Width = UiParts.DropdownWidth(new[] { "Update Saved Search" }, 180, _width), Text = "Update Saved Search",
                    BasicTooltipText = $"Save this search over the saved search \"{from.Query.Label}\" it was changed from.",
                };
                update.Click += (_, __) => _host.UpdateSaved();
            }
            _building = false;

            type.ValueChanged += (_, e) =>
            {
                if (_building) return;
                query.Type = e.CurrentValue == AnyType ? null : types.Keys.FirstOrDefault(t => ItemSearch.Spaced(t) == e.CurrentValue);
                query.Subtype = null;
                FillSubtypes(types, query.Type, null);
                Changed();
            };
            _subtype.ValueChanged += (_, e) =>
            {
                if (_building) return;
                query.Subtype = e.CurrentValue == AnySubtype || query.Type == null ? null
                    : types[query.Type].FirstOrDefault(t => ItemSearch.Spaced(t) == e.CurrentValue);
                Changed();
            };
            rarity.ValueChanged += (_, e) =>
            {
                if (_building) return;
                query.Rarity = e.CurrentValue == AnyRarity ? null : e.CurrentValue;
                Changed();
            };
            place.ValueChanged += (_, e) =>
            {
                if (_building) return;
                query.Place = e.CurrentValue == Everywhere ? null : e.CurrentValue;
                Changed();
            };
            binding.ValueChanged += (_, e) =>
            {
                if (_building) return;
                query.Binding = Enum.GetValues(typeof(BindingFilter)).Cast<BindingFilter>().First(b => ItemSearch.Describe(b) == e.CurrentValue);
                Changed();
            };
            grouping.ValueChanged += (_, e) =>
            {
                if (_building) return;
                query.Grouping = GroupingLabels.First(g => g.Value == e.CurrentValue).Key;
                Changed();
            };
            sort.ValueChanged += (_, e) =>
            {
                if (_building) return;
                query.Sort = Enum.GetValues(typeof(SearchSort)).Cast<SearchSort>().First(s => "Sort by " + ItemSearch.Describe(s) == e.CurrentValue);
                Changed();
            };
            clear.Click += (_, __) =>
            {
                _building = true;
                query.Type = query.Subtype = query.Rarity = query.Place = null;
                query.Binding = BindingFilter.Any;
                type.SelectedItem = AnyType;
                FillSubtypes(types, null, null);
                rarity.SelectedItem = AnyRarity;
                place.SelectedItem = Everywhere;
                binding.SelectedItem = ItemSearch.Describe(BindingFilter.Any);
                _building = false;
                Changed();
            };
        }

        /// <summary>A dropdown wide enough for its longest entry (Blish HUD's cuts off what doesn't fit), no wider than the row.</summary>
        private Dropdown AddDropdown(Container row, string tooltip, IEnumerable<string> items, string selected)
        {
            var list = items.ToList();
            var dropdown = new ScrollingDropdown
            {
                Parent = row, Width = UiParts.DropdownWidth(list, MinDropdownWidth, _width), BasicTooltipText = tooltip,
            };
            foreach (string item in list) dropdown.Items.Add(item);
            dropdown.SelectedItem = selected;
            return dropdown;
        }

        private void FillSubtypes(SortedDictionary<string, SortedSet<string>> types, string type, string selected)
        {
            bool building = _building;
            _building = true;
            _subtype.Items.Clear();
            _subtype.Items.Add(AnySubtype);
            if (type != null && types.TryGetValue(type, out var subtypes))
                foreach (string subtype in subtypes) _subtype.Items.Add(ItemSearch.Spaced(subtype));
            _subtype.SelectedItem = selected == null ? AnySubtype : ItemSearch.Spaced(selected);
            _subtype.Enabled = _subtype.Items.Count > 1;
            _building = building;
        }

        /// <summary>A saved search was added, removed, changed or given an icon: the dropdown is filled again.</summary>
        public void SavedChanged() => _savedChoice?.Refresh();

        private void Changed()
        {
            _host.QueryChanged();
            Refresh();
        }

        // ---- Results ----

        /// <summary>Runs the search again and shows what it finds, from the top.</summary>
        public void Refresh()
        {
            foreach (var control in _results) control.Dispose();
            _results.Clear();
            var result = _host.Result;
            var query = _host.Query;
            _save.Enabled = _host.Saved != null || !query.IsEmpty;

            if (result == null)
            {
                _host.SetCounts(null);
                AddText(_host.Loading ? "Loading your items…" : "Your items haven't been read yet: see the status line above.", Color.LightGray);
                return;
            }
            // Searched once: the chips count every advice found, and the results are those of the advice chosen.
            var found = ItemSearch.Find(result, query, _host.SearchOptions);
            _host.SetCounts(found.Where(Advices.Marked).GroupBy(Advices.Of).ToDictionary(g => g.Key, g => g.Count()));
            _shown = ItemSearch.Group(result, query, found.Where(_host.AdviceShown).ToList());

            if (query.IsEmpty)
            {
                AddText(Tips, Color.LightGray);
                return;
            }
            string from = !result.FromCache ? "" : _host.Loading ? " (from the saved list; reading your items again)" : " (from the saved list)";
            AddText(_shown.Summary(result) + from, ContentService.Colors.ColonialWhite);
            if (_shown.Hits.Count == 0) return;

            var sections = _shown.Groups.Where(g => g.Slots.Count > 0).Select(g => new Section
            {
                Place = g.Slots[0].Place,
                Title = Heading(result, g),
                Slots = g.Slots,
            });
            var grid = new SlotGrid(this, sections) { Parent = _content, Width = _width, ShowSectionCounts = false };
            grid.SlotClicked += slot =>
            {
                var target = Target(slot);
                // After the click: showing the place disposes this grid.
                if (target != null) UiParts.Later(() => _host.GoTo(target));
            };
            _results.Add(grid);
            _content.VerticalScrollOffset = 0;
        }

        private const string Tips =
            "Type in the search box above to find items anywhere on your account: every character's bags and equipped gear (with the runes, sigils and infusions in it), the shared slots, bank, material storage, Legendary Armory and the Trading Post.\n\n" +
            "Every word must be in the name, in any order. Put \"words in quotes\" to find them together. Type an item's id (or #id), or paste its chat code, to find exactly that item.\n\n" +
            "Or choose a filter above with the box empty, to list every item of a type, rarity, place or binding. Click an item to show it where it is; right-click it for more.";

        private void AddText(string text, Color color)
        {
            _results.Add(new Label
            {
                Parent = _content, Width = _width, AutoSizeHeight = true, WrapText = true,
                Font = GameService.Content.DefaultFont16, TextColor = color, Text = text,
            });
        }

        /// <summary>"Bank: 3 items, 1,250 in all"; the delivery box adds its coins.</summary>
        private static string Heading(CleanupResult result, SearchGroup group)
        {
            string heading = $"{group.Title}: {group.Slots.Count:N0} {(group.Slots.Count == 1 ? "item" : "items")}";
            if (group.Total != group.Slots.Count) heading += $", {group.Total:N0} in all";
            if (group.Slots[0].Place.Kind == PlaceKind.TradingPostDelivery && result.Account.DeliveryCoins > 0)
                heading += $", and {Advices.Coins(result.Account.DeliveryCoins)} to collect";
            return heading;
        }

        /// <summary>The slot a result shows in its place's view: itself, the gear it's in, or a merged result's first; null if it has no view.</summary>
        private Slot Target(Slot slot)
        {
            if (_shown != null && _shown.Merged.TryGetValue(slot, out var merged)) slot = merged.FirstOrDefault(s => HasView(s.Parent ?? s)) ?? merged[0];
            slot = slot.Parent ?? slot;
            return HasView(slot) ? slot : null;
        }

        /// <summary>Whether a slot is shown in a place's view: the advised places', gear a character wears now (under its bags) and the Trading Post's.</summary>
        private static bool HasView(Slot slot) => !slot.Place.SearchOnly || slot.EquippedNow || slot.Place.OnTradingPost;

        // ---- IGridHost ----

        public CleanupResult Result => _host.Result;

        public AsyncTexture2D IconOf(int itemId) => _host.IconOf(itemId);

        public Overlay.MarkerStyle MarkerStyle => _host.MarkerStyle;

        public int IconSize => _host.IconSize;

        // Results are already only the advice chosen.
        public bool Shown(Slot slot) => true;

        public bool ShowsMark(AdviceKind advice) => !_host.SearchHiddenMarks.Contains(advice);

        public Tooltip TooltipFor(Slot slot) => ItemTooltip.Create(slot, Result, IconOf, WhereLines(slot), _host.SearchShowsAdvice);

        /// <summary>Where a result is, for its tooltip; null for a plain slot (its place and "Also in").</summary>
        private List<Line> WhereLines(Slot slot)
        {
            var font = GameService.Content.DefaultFont12;
            var result = Result;
            if (_shown != null && _shown.Merged.TryGetValue(slot, out var merged))
            {
                var lines = new List<Line>();
                var places = merged.GroupBy(s => Where(result, s)).Select(g => (where: g.Key, count: g.Sum(s => (long)Math.Max(1, s.Count)))).ToList();
                foreach (var (where, count) in places.Take(10))
                    lines.Add(new Line { Text = $"{where}: {count:N0}", Font = font, Color = Color.LightGray });
                if (places.Count > 10) lines.Add(new Line { Text = $"and {places.Count - 10} more places", Font = font, Color = Color.LightGray });
                return lines;
            }
            if (slot.Parent == null && slot.Price == null) return null;
            var single = new List<Line> { new Line { Text = Where(result, slot), Font = font, Color = Color.LightGray } };
            if (slot.Price is int price)
                single.Add(new Line { Text = slot.Place.Kind == PlaceKind.BuyOrders ? "Ordered at, each" : "Listed at, each", Coins = price, Font = font, Color = Color.LightGray });
            return single;
        }

        /// <summary>"Aria, Bag 2"; for an upgrade, "In Berserker's Sword, Aria, Equipped Gear".</summary>
        private static string Where(CleanupResult result, Slot slot) =>
            slot.Parent == null ? slot.WhereText : $"In {result.Item(slot.Parent.ItemId)?.Name ?? "gear"}, {slot.Parent.WhereText}";

        public IEnumerable<ContextMenuStripItem> MenuFor(Slot slot)
        {
            var item = Result?.Item(slot.ItemId);
            if (item == null) yield break;

            var target = Target(slot);
            if (target != null)
                yield return UiParts.MenuItem("Show in Place", () => _host.GoTo(target), "Show the item where it is, in its place's view.");
            yield return UiParts.MenuItem("Copy Name", () => UiParts.Copy(item.Name, () => _host.Copied("its name")), "Copy the item's name.");
            foreach (var entry in _host.MenuFor(slot)) yield return entry;
            if (_host.Saved != null)
                yield return UiParts.MenuItem("Set as Search Icon", () => _host.SetSavedIcon(item.Id), "Show this saved search with this item's icon in Saved Searches.");
        }
    }

    /// <summary>
    /// The Search's saved searches: "Saved Searches:", the shown search's icon, and a dropdown listing Unsaved Search
    /// then every saved one by name, filled again whenever one is added, removed, changed or given an icon. Choosing
    /// one shows it; Remove Saved Search below takes the shown one out.
    /// </summary>
    internal sealed class SavedSearchChoice : Panel
    {
        private const string Heading = "Saved Searches:", Unsaved = "Unsaved Search";
        private const int RowHeight = 30, IconSize = 24, Gap = 8, MinWidth = 200, MaxText = 320;
        // Blish HUD's dropdown's own height.
        private const int DropdownHeight = 27;

        private readonly ISearchHost _host;
        private readonly Image _shownIcon;
        private readonly Dropdown _dropdown;
        private readonly int _maxWidth;
        // Each entry's saved search; null for the unsaved one.
        private readonly Dictionary<string, SavedSearch> _entries = new Dictionary<string, SavedSearch>();
        private bool _filling;

        public SavedSearchChoice(ISearchHost host, int width)
        {
            _host = host;
            Size = new Point(width, RowHeight);
            var font = GameService.Content.DefaultFont16;
            int headingWidth = (int)Math.Ceiling(font.MeasureString(Heading).Width) + 4;
            _ = new Label
            {
                Parent = this, Location = Point.Zero, Size = new Point(headingWidth, RowHeight), Text = Heading, Font = font,
                TextColor = ContentService.Colors.ColonialWhite, VerticalAlignment = VerticalAlignment.Middle,
            };
            _shownIcon = new Image { Parent = this, Location = new Point(headingWidth + Gap, (RowHeight - IconSize) / 2), Size = new Point(IconSize, IconSize) };
            int left = _shownIcon.Right + Gap;
            _maxWidth = Math.Max(MinWidth, width - left);
            _dropdown = new ScrollingDropdown
            {
                Parent = this, Location = new Point(left, (RowHeight - DropdownHeight) / 2),
                BasicTooltipText = "Choose a saved search to show it, or Unsaved Search for the one you're typing. Save Search below adds the shown search to the list.",
            };
            _dropdown.ValueChanged += (_, e) =>
            {
                if (_filling || !_entries.TryGetValue(e.CurrentValue ?? "", out var saved) || saved == _host.Saved) return;
                _host.ShowSearch(saved);
            };
            Refresh();
        }

        /// <summary>Fills the list again from the saved searches, with the shown one chosen.</summary>
        public void Refresh()
        {
            _filling = true;
            try
            {
                _entries.Clear();
                _dropdown.Items.Clear();
                var font = GameService.Content.DefaultFont14;
                string chosen = Unsaved;
                foreach (var saved in new SavedSearch[] { null }.Concat(_host.SavedSearches))
                {
                    string text = saved == null ? Unsaved : Fit(saved.Query.Label, font);
                    // Two saved searches can have the same name: each entry must be its own.
                    string entry = text;
                    for (int n = 2; _entries.ContainsKey(entry); n++) entry = $"{text} ({n})";
                    _entries[entry] = saved;
                    _dropdown.Items.Add(entry);
                    if (saved == _host.Saved) chosen = entry;
                }
                // As wide as its longest entry (Blish HUD's cuts off what doesn't fit).
                _dropdown.Width = UiParts.DropdownWidth(_entries.Keys, MinWidth, _maxWidth);
                _dropdown.SelectedItem = chosen;
                _shownIcon.Texture = _host.SearchIconOf(_host.Saved);
            }
            finally { _filling = false; }
        }

        /// <summary>A name cut with "…" so no entry is wider than <see cref="MaxText"/>.</summary>
        private static string Fit(string text, BitmapFont font)
        {
            if (font.MeasureString(text).Width <= MaxText) return text;
            while (text.Length > 1 && font.MeasureString(text + "…").Width > MaxText) text = text.Substring(0, text.Length - 1);
            return text.TrimEnd(' ', ',') + "…";
        }
    }
}
