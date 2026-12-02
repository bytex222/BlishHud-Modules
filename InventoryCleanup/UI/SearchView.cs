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
        SearchOptions SearchOptions { get; }
        ExternalLinks Links { get; }
        /// <summary>The search shown: the unsaved one, or the saved one chosen.</summary>
        SearchQuery Query { get; }
        /// <summary>The saved search chosen in the list; null for the unsaved one.</summary>
        SavedSearch Saved { get; }
        /// <summary>Whether a slot's advice is among those the advice chips show.</summary>
        bool AdviceShown(Slot slot);
        /// <summary>The query changed (a filter, Group By, Sort): saves it to the chosen saved search.</summary>
        void QueryChanged();
        /// <summary>Saves the shown search to the list, or removes the chosen saved search.</summary>
        void ToggleSaved();
        /// <summary>The saved searches, in the order saved.</summary>
        IReadOnlyList<SavedSearch> SavedSearches { get; }
        /// <summary>A saved search's icon (its item's, or the magnifier with a heart); the magnifier for null, the unsaved search.</summary>
        AsyncTexture2D SearchIconOf(SavedSearch saved);
        /// <summary>Shows a saved search, or the unsaved one for null.</summary>
        void ShowSearch(SavedSearch saved);
        void RemoveSaved(SavedSearch saved);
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
        private SavedSearchBar _savedBar;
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
            var types = ItemSearch.Types(result);

            // The saved searches, above the filters, once there are any.
            if (_host.SavedSearches.Count > 0) _savedBar = new SavedSearchBar(_host) { Parent = _content, Width = _width };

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
            var grouping = AddDropdown(row, "By Place: each place's items under its name. Merged: each item once, its stacks added up, within each place or across them all.",
                GroupingLabels.Values, GroupingLabels[query.Grouping]);
            var sort = AddDropdown(row, "The order of the items under each heading. Value: Trading Post sell listing (else what a merchant pays) times the count.",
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
                    ? "Keep this search in Saved Searches at the top, to run it again with one click. Right-click a result to show the search with its icon."
                    : "Take this search out of Saved Searches.",
            };
            save.Click += (_, __) => _host.ToggleSaved();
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
            var font = GameService.Content.DefaultFont14;
            // Blish HUD's dropdown leaves 5 px left of the text and its arrow (16 px) and margins right of it.
            int widest = list.Count == 0 ? 0 : (int)Math.Ceiling(list.Max(i => font.MeasureString(i ?? "").Width));
            var dropdown = new Dropdown
            {
                Parent = row, Width = Math.Min(_width, Math.Max(MinDropdownWidth, widest + 42)), BasicTooltipText = tooltip,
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

        /// <summary>A saved search was added, removed, renamed or given an icon: its row is laid out again.</summary>
        public void SavedChanged() => _savedBar?.Refresh();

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
                return;
            }
            // The chips count every advice the search finds; the results are then those of the advice chosen.
            var all = ItemSearch.Run(result, query, _host.SearchOptions, _ => true);
            _host.SetCounts(all.Hits.Where(Advices.Marked).GroupBy(Advices.Of).ToDictionary(g => g.Key, g => g.Count()));
            _shown = ItemSearch.Run(result, query, _host.SearchOptions, _host.AdviceShown);

            if (query.IsEmpty)
            {
                AddText(Tips, Color.LightGray);
                return;
            }
            AddText(_shown.Summary(result) + (result.FromCache ? " (from the saved list; reading your items again)" : ""), ContentService.Colors.ColonialWhite);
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
                if (target != null) _host.GoTo(target);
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
            if (_shown != null && _shown.Merged.TryGetValue(slot, out var merged)) slot = merged.FirstOrDefault(s => !(s.Parent ?? s).Place.SearchOnly) ?? merged[0];
            slot = slot.Parent ?? slot;
            return slot.Place.SearchOnly ? null : slot;
        }

        // ---- IGridHost ----

        public CleanupResult Result => _host.Result;

        public AsyncTexture2D IconOf(int itemId) => _host.IconOf(itemId);

        public Overlay.MarkerStyle MarkerStyle => _host.MarkerStyle;

        // Results are already only the advice chosen.
        public bool Shown(Slot slot) => true;

        public Tooltip TooltipFor(Slot slot) => ItemTooltip.Create(slot, Result, IconOf, WhereLines(slot));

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
            if (slot.Parent == null && slot.Tabs == null && slot.Price == null) return null;
            var single = new List<Line> { new Line { Text = Where(result, slot), Font = font, Color = Color.LightGray } };
            if (slot.Tabs != null && slot.Tabs.Count > 0)
                single.Add(new Line { Text = $"Equipment {(slot.Tabs.Count == 1 ? "template" : "templates")} {string.Join(", ", slot.Tabs)}", Font = font, Color = Color.LightGray });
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

            ContextMenuStripItem Add(string text, Action action, string tooltip)
            {
                var menuItem = new ContextMenuStripItem(text) { BasicTooltipText = tooltip };
                menuItem.Click += (_, __) => action();
                return menuItem;
            }

            var target = Target(slot);
            if (target != null)
                yield return Add("Show in Place", () => _host.GoTo(target), "Show the item where it is, in its place's view.");
            yield return Add("Copy Name", () => _ = ClipboardUtil.WindowsClipboardService.SetTextAsync(item.Name ?? ""), "Copy the item's name.");
            foreach (var entry in _host.MenuFor(slot)) yield return entry;
            foreach (var link in _host.Links.All)
                yield return Add(link.Name, () => ExternalLinks.Open(link, item), "Open the item on this website. Edit the list in external-links.json in the module's folder.");
            if (_host.Saved != null)
                yield return Add("Set as Search Icon", () => _host.SetSavedIcon(item.Id), "Show this saved search with this item's icon in Saved Searches.");
        }
    }

    /// <summary>
    /// The Search's saved searches, a chip each (its icon and name) after the unsaved search's, wrapping onto as many
    /// rows as they need; the one shown is lit. Click one to show it; right-click a saved one to remove it.
    /// </summary>
    internal sealed class SavedSearchBar : Control
    {
        private const string Heading = "Saved Searches:", Unsaved = "Unsaved Search";
        private const int ChipHeight = 26, IconSize = 20, Gap = 6, MaxText = 220;

        private readonly ISearchHost _host;
        private readonly ContextMenuStrip _menu;
        // Null for the unsaved search.
        private readonly List<(Rectangle bounds, SavedSearch saved, string text)> _chips = new List<(Rectangle, SavedSearch, string)>();
        private int _headingWidth;
        private int _laidOutWidth = -1;
        private SavedSearch _menuSaved;

        public SavedSearchBar(ISearchHost host)
        {
            _host = host;
            _menu = new ContextMenuStrip(MenuItems);
        }

        public void Refresh()
        {
            _laidOutWidth = -1;
            Layout();
        }

        protected override void OnResized(ResizedEventArgs e)
        {
            base.OnResized(e);
            Layout();
        }

        private void Layout()
        {
            if (_laidOutWidth == Width) return;
            _laidOutWidth = Width;
            _chips.Clear();
            var font = GameService.Content.DefaultFont14;
            _headingWidth = (int)Math.Ceiling(GameService.Content.DefaultFont16.MeasureString(Heading).Width) + 10;
            int x = _headingWidth, y = 0;
            foreach (var saved in new SavedSearch[] { null }.Concat(_host.SavedSearches))
            {
                string text = saved == null ? Unsaved : Fit(saved.Query.Label, font);
                int width = 4 + IconSize + 6 + (int)Math.Ceiling(font.MeasureString(text).Width) + 8;
                if (x > _headingWidth && x + width > Width) { x = _headingWidth; y += ChipHeight + 4; }
                _chips.Add((new Rectangle(x, y, width, ChipHeight), saved, text));
                x += width + Gap;
            }
            Height = y + ChipHeight;
        }

        /// <summary>A name cut with "…" so no chip is wider than <see cref="MaxText"/>.</summary>
        private static string Fit(string text, BitmapFont font)
        {
            if (font.MeasureString(text).Width <= MaxText) return text;
            while (text.Length > 1 && font.MeasureString(text + "…").Width > MaxText) text = text.Substring(0, text.Length - 1);
            return text.TrimEnd(' ', ',') + "…";
        }

        private (Rectangle bounds, SavedSearch saved, string text)? ChipAt(Point point)
        {
            foreach (var chip in _chips)
                if (chip.bounds.Contains(point)) return chip;
            return null;
        }

        protected override void OnMouseMoved(MouseEventArgs e)
        {
            base.OnMouseMoved(e);
            var chip = ChipAt(RelativeMousePosition);
            BasicTooltipText = chip == null ? null
                : chip.Value.saved == null ? "Show the search you're typing, not saved."
                : $"Saved search: {chip.Value.saved.Query.Label}. Right-click to remove it.";
        }

        protected override void OnClick(MouseEventArgs e)
        {
            base.OnClick(e);
            if (ChipAt(RelativeMousePosition) is var chip && chip != null && chip.Value.saved != _host.Saved) _host.ShowSearch(chip.Value.saved);
        }

        protected override void OnRightMouseButtonReleased(MouseEventArgs e)
        {
            base.OnRightMouseButtonReleased(e);
            _menuSaved = ChipAt(RelativeMousePosition)?.saved;
            if (_menuSaved != null) _menu.Show(GameService.Input.Mouse.Position);
        }

        private IEnumerable<ContextMenuStripItem> MenuItems()
        {
            var saved = _menuSaved;
            if (saved == null) yield break;
            var remove = new ContextMenuStripItem("Remove Saved Search") { BasicTooltipText = "Take this search out of Saved Searches." };
            remove.Click += (_, __) => GameService.Overlay.QueueMainThreadUpdate(___ => _host.RemoveSaved(saved));
            yield return remove;
        }

        protected override void DisposeControl()
        {
            _menu.Dispose();
            base.DisposeControl();
        }

        protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
        {
            Layout();
            var pixel = ContentService.Textures.Pixel;
            var font = GameService.Content.DefaultFont14;
            spriteBatch.DrawStringOnCtrl(this, Heading, GameService.Content.DefaultFont16, new Rectangle(0, 0, _headingWidth, ChipHeight),
                ContentService.Colors.ColonialWhite, false, HorizontalAlignment.Left, VerticalAlignment.Middle);
            var mouse = RelativeMousePosition;
            var shown = _host.Saved;
            foreach (var (rect, saved, text) in _chips)
            {
                bool on = saved == shown;
                spriteBatch.DrawOnCtrl(this, pixel, rect, on ? new Color(0x3A, 0x34, 0x28) : Color.Black * 0.5f);
                if (MouseOver && rect.Contains(mouse)) spriteBatch.DrawOnCtrl(this, pixel, rect, Color.White * 0.12f);
                Overlay.Markers.Frame(rect, on ? ContentService.Colors.ColonialWhite : Color.White * 0.2f, 1, (r, c) => spriteBatch.DrawOnCtrl(this, pixel, r, c));
                spriteBatch.DrawOnCtrl(this, _host.SearchIconOf(saved), new Rectangle(rect.X + 4, rect.Y + (ChipHeight - IconSize) / 2, IconSize, IconSize));
                spriteBatch.DrawStringOnCtrl(this, text, font, new Rectangle(rect.X + 4 + IconSize + 6, rect.Y, rect.Width - IconSize - 10, rect.Height),
                    on ? ContentService.Colors.ColonialWhite : Color.White, false, HorizontalAlignment.Left, VerticalAlignment.Middle);
            }
        }
    }
}
