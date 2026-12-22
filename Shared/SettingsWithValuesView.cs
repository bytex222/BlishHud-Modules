using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Blish_HUD;
using Humanizer;
using Blish_HUD.Content;
using Blish_HUD.Controls;
using Blish_HUD.Graphics.UI;
using Blish_HUD.Input;
using Blish_HUD.Settings;
using Blish_HUD.Settings.UI.Views;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoGame.Extended.BitmapFonts;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// Keeps a scrolling page where it was when its height changes (a group opened or shut). Blish HUD's scrollbar
    /// jumps back to the top whenever its page's height changes (its <c>RecalculateLayout</c> sets ScrollDistance to 0),
    /// and nested auto-sized panels settle over a few frames, so for a short while after <see cref="Hold"/> every such
    /// reset is undone, putting the page back at the same distance in pixels from its top.
    /// </summary>
    internal sealed class ScrollKeeper
    {
        private static readonly FieldInfo ScrollbarField =
            typeof(Panel).GetField("_panelScrollbar", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Panel, ScrollKeeper> Keepers =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Panel, ScrollKeeper>();

        /// <summary>How long after a change resets are undone: long enough for nested panels' sizes to settle.</summary>
        private static readonly TimeSpan HoldFor = TimeSpan.FromMilliseconds(500);

        private readonly Panel _page;
        private readonly Scrollbar _scrollbar;
        private int _offset;
        private DateTime _until;
        private bool _restoring;

        private ScrollKeeper(Panel page, Scrollbar scrollbar)
        {
            _page = page;
            _scrollbar = scrollbar;
            scrollbar.PropertyChanged += OnScrollbarChanged;
            page.MouseWheelScrolled += (_, __) => _until = DateTime.MinValue; // the player scrolling takes over
        }

        /// <summary>Keeps the scrolling page holding <paramref name="control"/> where it is now while its height changes.</summary>
        public static void Hold(Control control)
        {
            try
            {
                var page = ScrollingParent(control);
                if (page == null || !(ScrollbarField?.GetValue(page) is Scrollbar scrollbar)) return;
                var keeper = Keepers.GetValue(page, p => new ScrollKeeper(p, scrollbar));
                if (keeper._scrollbar != scrollbar) return; // replaced since (CanScroll turned off and on)
                keeper._offset = page.VerticalScrollOffset;
                keeper._until = DateTime.UtcNow + HoldFor;
            }
            catch (Exception)
            {
                // A Blish HUD without that field: the page jumps to the top, as it always did.
            }
        }

        private static Panel ScrollingParent(Control control)
        {
            for (var c = control.Parent; c != null; c = c.Parent)
                if (c is Panel panel && panel.CanScroll) return panel;
            return null;
        }

        private void OnScrollbarChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_restoring || e.PropertyName != nameof(Scrollbar.ScrollDistance)) return;
            if (_offset <= 0 || _scrollbar.ScrollDistance != 0 || DateTime.UtcNow > _until) return;

            // The page's scrollable height, worked out as the scrollbar does.
            int lowest = _page.ContentRegion.Height;
            foreach (var child in _page.Children)
                if (child.Visible) lowest = Math.Max(lowest, child.Bottom);
            int diff = lowest - _page.ContentRegion.Height;
            if (diff <= 0) return;

            _restoring = true;
            try { _scrollbar.ScrollDistance = Math.Min(1f, _offset / (float)diff); }
            finally { _restoring = false; }
        }
    }

    /// <summary>
    /// A titled group of settings, with optional buttons below them. Every section has a title, the first on a page
    /// too; a null title (no heading, just indented) is only for a view built from a whole setting collection.
    /// </summary>
    /// <summary>
    /// The choices of a text setting shown as a dropdown (<see cref="SettingsWithValuesView.Choices"/>): the values and
    /// their labels, listed when the row is built and again whenever a setting in <see cref="RefreshOn"/> changes.
    /// </summary>
    internal sealed class StringChoices
    {
        public Func<IEnumerable<(string value, string label)>> Items { get; }
        public SettingEntry[] RefreshOn { get; }

        public StringChoices(Func<IEnumerable<(string value, string label)>> items, params SettingEntry[] refreshOn)
        {
            Items = items;
            RefreshOn = refreshOn ?? Array.Empty<SettingEntry>();
        }
    }

    internal sealed class SettingsSection
    {
        public string Title { get; }
        public IReadOnlyList<SettingEntry> Entries { get; }
        public (string text, string tooltip, Action click)[] Buttons { get; }
        /// <summary>Optional: adds controls of the module's own after the settings, before the buttons.</summary>
        public Action<FlowPanel> BuildExtra { get; set; }
        /// <summary>
        /// Draws the section in Blish HUD's bordered box (its panels' tint and gold corner accents), for pages that hold
        /// several groups of the same kind (Minimap Clocks' lines, Tyria Search's two sets of markers).
        /// </summary>
        public bool Boxed { get; set; }
        /// <summary>
        /// Boxed sections only: a plain dark box (Blish HUD's panel tint, as Instant Inventory Items's layouts list) instead of the
        /// bordered one.
        /// </summary>
        public bool Tinted { get; set; }
        /// <summary>
        /// Optional, boxed sections only: adds controls (buttons) at the right end of the heading's line. They're laid out
        /// from their own positions; the strip is as big as they are.
        /// </summary>
        public Action<Container> BuildHeader { get; set; }
        /// <summary>
        /// Optional: a sub-heading over a group of the section's settings, before the setting it's keyed by (Cursor
        /// Customizations' Horizontal Line and Vertical Line in each state's lines).
        /// </summary>
        public Dictionary<SettingEntry, string> Subheadings { get; set; }
        /// <summary>Optional: collapsible groups after the section's settings, before its own controls and buttons.</summary>
        public IReadOnlyList<SettingsGroup> Groups { get; set; }

        public SettingsSection(string title, IEnumerable<SettingEntry> entries, params (string text, string tooltip, Action click)[] buttons)
        {
            Title = title;
            Entries = entries.ToList();
            Buttons = buttons;
        }
    }

    /// <summary>
    /// A collapsible group of settings in a section (Cursor Customizations' Mouse, Click Effect and lines in each state's
    /// box): a heading with an arrow, clicked to show or hide what's under it, indented one step. Its items are settings
    /// and groups of their own, in order. Whether it's open is remembered by <see cref="Key"/> while Blish HUD runs.
    /// </summary>
    internal sealed class SettingsGroup
    {
        public string Key { get; }
        public string Title { get; }
        /// <summary><see cref="SettingEntry"/>s and <see cref="SettingsGroup"/>s.</summary>
        public IReadOnlyList<object> Items { get; }
        /// <summary>Open the first time it's shown.</summary>
        public bool Expanded { get; set; }
        /// <summary>Optional: adds controls of the module's own after the group's items.</summary>
        public Action<FlowPanel> BuildExtra { get; set; }

        public SettingsGroup(string key, string title, IEnumerable<object> items)
        {
            Key = key;
            Title = title;
            Items = items.ToList();
        }

        /// <summary>Every setting in the group and the groups in it, with how many groups deep it is (1 for this one's own).</summary>
        internal IEnumerable<(SettingEntry entry, int depth)> AllEntries(int depth = 1)
        {
            foreach (var item in Items)
            {
                if (item is SettingEntry entry) yield return (entry, depth);
                else if (item is SettingsGroup group)
                    foreach (var inner in group.AllEntries(depth + 1)) yield return inner;
            }
        }
    }

    /// <summary>
    /// A settings page laid out as the game's Options window: sections with a plain heading and their settings indented
    /// below it; a true/false setting as a checkbox with its name to the right; any other as "Name:" with its control in
    /// a column (200 px right of the heading at the game's Normal UI size, further if a name needs it). All text is in
    /// Blish HUD's font, drawn by Blish HUD (its Label, <see cref="SectionPanel"/>). Whole-number sliders also get
    /// a box showing their value; it can be typed into, and the value is applied on Enter or when the box loses focus.
    /// Sliders defined with <see cref="SliderSettings.DefineSlider"/> also get a Default button. Optional buttons go
    /// below a section's settings. Each tab of a module's <see cref="SettingsWindow"/> shows one of these.
    /// </summary>
    internal class SettingsWithValuesView : View
    {
        // The game's Options window at Normal UI size, in its pixels ÷ 0.897 (Blish HUD's scale there) = UI units.
        private const int CheckRowHeight = 18;     // 16 px from one checkbox row to the next
        private const int RowHeight = 27;          // 24 px between other rows
        private const int ControlHeight = 23;      // a dropdown or box, 21 px
        private const int CheckboxTextX = 21;      // a checkbox's name starts 19 px right of the box's left edge
        private const int ControlColumn = 205;     // controls 200 px right of the heading, so 184 px past the indent
        private const int ControlWidth = 276;      // 248 px
        private const int NameGap = 12;            // the least room between a name and its control
        private const int SectionGap = 10;         // 9 px more between sections
        private const int ValueBoxWidth = 60;
        private const int DefaultButtonWidth = 72;
        private const int BoxPadding = 6;          // inside a boxed section's border, round its heading and rows

        private readonly SettingCollection _settings;
        private readonly (string text, string tooltip, Action click)[] _buttons;
        private readonly SettingsSection[] _sections;
        private readonly List<Action> _unsubscribe = new List<Action>();
        private int _controlX; // where controls start, from a row's left edge

        /// <summary>
        /// Optional: whole-number settings with values shown, and typeable, as names ("Every Update", "Never"),
        /// usually the slider's ends. The value box is widened to fit them.
        /// </summary>
        public Dictionary<SettingEntry<int>, Dictionary<int, string>> NamedValues { get; } = new Dictionary<SettingEntry<int>, Dictionary<int, string>>();

        /// <summary>
        /// Optional: text settings shown as a dropdown of choices (value and label) rather than a text box, for lists
        /// only known at run time (Cursor Customizations' images). Blish HUD's dropdown doesn't scroll, so keep each list
        /// short enough to fit the screen.
        /// </summary>
        public Dictionary<SettingEntry<string>, StringChoices> Choices { get; } = new Dictionary<SettingEntry<string>, StringChoices>();

        /// <summary>Every setting in the collection, in order, then the buttons.</summary>
        public SettingsWithValuesView(SettingCollection settings, params (string text, string tooltip, Action click)[] buttons)
        {
            _settings = settings;
            _buttons = buttons;
        }

        public SettingsWithValuesView(params SettingsSection[] sections)
        {
            _sections = sections;
        }

        protected override void Build(Container buildPanel)
        {
            var flow = ScrollingPage(buildPanel, new Vector2(13, 10)); // 12 px and 9 px in from the edges
            flow.ControlPadding = new Vector2(0, SectionGap);

            // The control column moves right only if a name ("Name:") needs more room than the game's column gives.
            var sections = _sections ?? new[] { new SettingsSection(null, _settings.Entries, _buttons) };
            // A group's rows are indented a step for each group they're in, and their controls moved back the same, so
            // every control on the page is in one column.
            int widest = sections.SelectMany(section => section.Entries.Select(e => (entry: e, depth: 0))
                    .Concat((section.Groups ?? Array.Empty<SettingsGroup>()).SelectMany(g => g.AllEntries())))
                .Where(item => Shown(new[] { item.entry }).Any() && !(item.entry is SettingEntry<bool>))
                .Select(item => NameWidth(item.entry) + item.depth * SectionPanel.Indent).DefaultIfEmpty(0).Max();
            _controlX = Math.Max(ControlColumn, widest + NameGap);

            foreach (var section in sections)
            {
                SectionPanel group;
                if (section.Boxed)
                {
                    group = BuildBox(flow, section);
                }
                else
                {
                    group = new SectionPanel { Parent = flow, Heading = section.Title, FirstRowInset = FirstRowInset(section) };
                    KeepWidth(flow, group, 30); // the outer padding each side, clear of the scrollbar
                }
                BuildEntries(group, section.Entries, section.Subheadings);
                if (section.Groups != null)
                    foreach (var settingsGroup in section.Groups) BuildGroup(group, settingsGroup, 1);
                section.BuildExtra?.Invoke(group);
                BuildButtons(group, section.Buttons);
            }
        }

        /// <summary>
        /// A boxed section: Blish HUD's bordered panel (as its own settings use) holding the section, with the optional
        /// header controls at the right of the heading's line. The header is the box's child, not the section's, as a flow
        /// panel lays out every child it has. Returns the section, which is filled as an unboxed one is.
        /// </summary>
        private static SectionPanel BuildBox(FlowPanel flow, SettingsSection section)
        {
            var box = new Panel
            {
                Parent = flow,
                ShowBorder = !section.Tinted,
                ShowTint = section.Tinted,
                HeightSizingMode = SizingMode.AutoSize,
                AutoSizePadding = new Point(0, BoxPadding),
            };
            KeepWidth(flow, box, 30); // the outer padding each side, clear of the scrollbar
            var group = new SectionPanel
            {
                Parent = box,
                Heading = section.Title,
                FirstRowInset = FirstRowInset(section),
                Location = new Point(BoxPadding, BoxPadding),
            };

            Panel header = null;
            if (section.BuildHeader != null)
            {
                header = new Panel { Parent = box, ZIndex = group.ZIndex + 1 };
                section.BuildHeader(header);
                int width = 0, height = 0;
                foreach (var child in header.Children)
                {
                    width = Math.Max(width, child.Right);
                    height = Math.Max(height, child.Bottom);
                }
                header.Size = new Point(width, height);
            }

            void Fit()
            {
                group.Width = Math.Max(0, box.ContentRegion.Width - 2 * BoxPadding);
                if (header != null)
                    header.Location = new Point(group.Right - header.Width,
                        Math.Max(0, group.Top + (SectionPanel.HeadingLine - header.Height) / 2));
            }

            Fit();
            box.ContentResized += (_, __) => Fit();
            return group;
        }

        /// <summary>
        /// A page's scrolling list, as Event Table builds it: a plain panel the size of the window's content area,
        /// holding a top-to-bottom flow panel that fills it and scrolls.
        /// </summary>
        internal static FlowPanel ScrollingPage(Container buildPanel, Vector2 outerPadding)
        {
            var page = new Panel
            {
                Parent = buildPanel,
                Size = buildPanel.ContentRegion.Size,
                WidthSizingMode = SizingMode.Fill, // follows the window when it's resized
                HeightSizingMode = SizingMode.Fill,
            };
            return new FlowPanel
            {
                Parent = page,
                Size = page.ContentRegion.Size,
                WidthSizingMode = SizingMode.Fill,
                HeightSizingMode = SizingMode.Fill,
                FlowDirection = ControlFlowDirection.SingleTopToBottom,
                OuterControlPadding = outerPadding,
                CanScroll = true, // set last: Panel places its scrollbar from the size it has then
            };
        }

        /// <summary>
        /// Keeps <paramref name="control"/> as wide as <paramref name="flow"/> less <paramref name="less"/>, now and when
        /// the window is resized. (Fill sizing would run it under the scrollbar.)
        /// </summary>
        internal static void KeepWidth(Control flow, Control control, int less)
        {
            control.Width = Math.Max(0, flow.Width - less);
            flow.Resized += (_, __) => control.Width = Math.Max(0, flow.Width - less);
        }

        /// <summary>
        /// For a module's own list in a section (<see cref="SettingsSection.BuildExtra"/>), whose rows are laid out from
        /// its width: keeps it as wide as <paramref name="parent"/>'s content less <paramref name="less"/> when the window
        /// is resized, calling <paramref name="relayout"/> (which rebuilds its rows) whenever the width changes.
        /// </summary>
        internal static void FollowWidth(Container parent, Control list, int less, Action relayout)
        {
            parent.ContentResized += (_, __) =>
            {
                int width = Math.Max(0, parent.ContentRegion.Width - less);
                if (width == list.Width) return;
                list.Width = width;
                relayout();
            };
        }

        /// <summary>
        /// How far below a section's first row's top its checkbox or control starts, so the gap under the heading is the
        /// same to what's seen whether that row is a checkbox (16 px box in an 18 px row) or a box, dropdown or slider
        /// row (23 px control in a 27 px row). The module's own controls and buttons start at their top.
        /// </summary>
        private static int FirstRowInset(SettingsSection section)
        {
            var first = Shown(section.Entries).FirstOrDefault();
            if (first == null) return 0;
            if (first is SettingEntry<bool>) return (CheckRowHeight - 16) / 2;
            if (first is SettingEntry<int> || first is SettingEntry<KeyBinding> || first is SettingEntry<string> || first.SettingType.IsEnum)
                return (RowHeight - ControlHeight) / 2;
            return 0; // Blish HUD's own view
        }

        /// <summary>The settings that get a row: hidden sub-collections hold values the module saves itself.</summary>
        private static IEnumerable<SettingEntry> Shown(IEnumerable<SettingEntry> entries) =>
            entries.Where(e => e.SessionDefined && !(e is SettingEntry<SettingCollection> sub && !sub.Value.RenderInUi));

        /// <summary>A setting's name as its row shows it: "Name:", as the game's Options window does.</summary>
        private static string Name(SettingEntry entry) => (entry.DisplayName ?? "") + ":";

        /// <summary>A setting's name's width in UI units, as its label draws it (Blish HUD's usual font).</summary>
        private static int NameWidth(SettingEntry entry) =>
            (int)Math.Ceiling(GameService.Content.DefaultFont16.MeasureString(Name(entry)).Width);

        private void BuildEntries(FlowPanel group, IEnumerable<SettingEntry> entries, Dictionary<SettingEntry, string> subheadings = null,
            int depth = 0)
        {
            int controlX = _controlX - depth * SectionPanel.Indent;
            foreach (var entry in Shown(entries))
            {
                if (subheadings != null && subheadings.TryGetValue(entry, out string subheading))
                {
                    // In the headings' colour, in the rows' font, a row's height.
                    _ = new Label
                    {
                        Parent = group,
                        Text = subheading,
                        Font = GameService.Content.DefaultFont16,
                        TextColor = ContentService.Colors.ColonialWhite,
                        Size = new Point(ControlColumn, RowHeight),
                        VerticalAlignment = VerticalAlignment.Bottom,
                    };
                }

                // Each row sits in its own holder so it can be rebuilt in place when the setting is disabled or enabled.
                var holder = new Panel
                {
                    Parent = group,
                    WidthSizingMode = SizingMode.Fill,
                    HeightSizingMode = SizingMode.AutoSize,
                };
                // The row's own handlers, let go of when it's rebuilt, so they don't pile up while the view is open.
                Action unsubscribeRow = BuildRow(holder, entry, controlX);

                void OnDisabledChanged(SettingEntry changed)
                {
                    if (changed != entry) return;
                    unsubscribeRow?.Invoke();
                    foreach (var child in holder.Children.ToList()) child.Dispose();
                    unsubscribeRow = BuildRow(holder, entry, controlX);
                }

                SettingsUsedWhen.DisabledChanged += OnDisabledChanged;
                _unsubscribe.Add(() =>
                {
                    SettingsUsedWhen.DisabledChanged -= OnDisabledChanged;
                    unsubscribeRow?.Invoke();
                    unsubscribeRow = null;
                });
            }
        }

        /// <summary>Whether each group was open when last shown, by its key, while Blish HUD runs.</summary>
        private static readonly Dictionary<string, bool> GroupsOpen = new Dictionary<string, bool>();

        /// <summary>
        /// A collapsible group: its heading, then its items in a panel indented one step, hidden (and no height, so the
        /// page closes up) while it's shut. <paramref name="depth"/> is how many groups deep its rows are.
        /// </summary>
        private void BuildGroup(FlowPanel parent, SettingsGroup group, int depth)
        {
            var header = new GroupHeader { Parent = parent, Text = group.Title, Height = RowHeight };
            var body = new FlowPanel
            {
                Parent = parent,
                FlowDirection = ControlFlowDirection.SingleTopToBottom,
                WidthSizingMode = SizingMode.Fill,
                HeightSizingMode = SizingMode.AutoSize,
                OuterControlPadding = new Vector2(SectionPanel.Indent, 0),
            };
            foreach (var item in group.Items)
            {
                if (item is SettingEntry entry) BuildEntries(body, new[] { entry }, null, depth);
                else if (item is SettingsGroup inner) BuildGroup(body, inner, depth + 1);
            }
            group.BuildExtra?.Invoke(body);

            void Show(bool open)
            {
                GroupsOpen[group.Key] = open;
                header.Expanded = open;
                body.Visible = open;
                if (open)
                {
                    body.HeightSizingMode = SizingMode.AutoSize;
                }
                else
                {
                    // A hidden child still counts in its parent's size, so it's made nothing at the top.
                    body.HeightSizingMode = SizingMode.Standard;
                    body.Location = Point.Zero;
                    body.Height = 0;
                }
                parent.RecalculateLayout();
            }

            Show(GroupsOpen.TryGetValue(group.Key, out bool wasOpen) ? wasOpen : group.Expanded);
            header.Click += (_, __) =>
            {
                ScrollKeeper.Hold(header);
                Show(!header.Expanded);
            };
        }

        /// <returns>Removes the row's handlers from the setting; null if it has none.</returns>
        private Action BuildRow(Container holder, SettingEntry entry, int controlX)
        {
            bool enabled = !SettingsUsedWhen.IsDisabled(entry);
            var row = new Panel
            {
                Parent = holder,
                Size = new Point(controlX + ControlWidth + 6 + DefaultButtonWidth + 4, entry is SettingEntry<bool> ? CheckRowHeight : RowHeight),
            };

            switch (entry)
            {
                case SettingEntry<bool> boolEntry:
                    return BuildBoolRow(row, boolEntry, enabled);
                case SettingEntry<int> intEntry:
                    AddName(row, entry, enabled, controlX);
                    return BuildIntRow(row, intEntry, controlX, enabled);
                case SettingEntry<KeyBinding> keyEntry:
                    AddName(row, entry, enabled, controlX);
                    BuildKeyRow(row, keyEntry, controlX, enabled);
                    return null; // the binding is changed in place, so there's nothing to follow
                case SettingEntry<string> stringEntry:
                    AddName(row, entry, enabled, controlX);
                    return Choices.TryGetValue(stringEntry, out var choices)
                        ? BuildChoiceRow(row, stringEntry, choices, controlX, enabled)
                        : BuildStringRow(row, stringEntry, controlX, enabled);
            }

            if (entry.SettingType.IsEnum)
            {
                AddName(row, entry, enabled, controlX);
                var build = typeof(SettingsWithValuesView).GetMethod(nameof(BuildEnumRow), BindingFlags.NonPublic | BindingFlags.Static)
                    .MakeGenericMethod(entry.SettingType);
                return (Action)build.Invoke(null, new object[] { row, entry, controlX, enabled });
            }

            // Anything else: Blish HUD's own view, across the row.
            row.Dispose();
            var view = SettingView.FromType(entry, controlX + ControlWidth);
            if (view == null) return null;
            var container = new ViewContainer
            {
                Parent = holder,
                WidthSizingMode = SizingMode.Fill,
                HeightSizingMode = SizingMode.AutoSize,
            };
            container.Show(view);
            return null; // Blish HUD's own view lets go of the setting when it unloads
        }

        /// <summary>"Name:" at the row's left, a Blish HUD label in its usual font.</summary>
        private static void AddName(Container row, SettingEntry entry, bool enabled, int controlX)
        {
            _ = new Label
            {
                Parent = row,
                Text = Name(entry),
                Font = GameService.Content.DefaultFont16,
                BasicTooltipText = entry.Description,
                Size = new Point(controlX, RowHeight),
                VerticalAlignment = VerticalAlignment.Middle,
                TextColor = enabled ? Color.White : Control.StandardColors.DisabledText,
            };
        }

        /// <summary>The game's checkbox row: the box, then the setting's name, which can be clicked too.</summary>
        private static Action BuildBoolRow(Container row, SettingEntry<bool> entry, bool enabled)
        {
            var checkbox = new Checkbox
            {
                Parent = row,
                Checked = entry.Value,
                BasicTooltipText = entry.Description,
                Location = new Point(0, (CheckRowHeight - 16) / 2),
                Enabled = enabled,
            };
            checkbox.CheckedChanged += (_, e) => { if (entry.Value != e.Checked) entry.Value = e.Checked; };

            var name = new Label
            {
                Parent = row,
                Text = entry.DisplayName,
                Font = GameService.Content.DefaultFont16,
                BasicTooltipText = entry.Description,
                Location = new Point(CheckboxTextX, 0),
                Size = new Point(row.Width - CheckboxTextX, CheckRowHeight),
                VerticalAlignment = VerticalAlignment.Middle,
                TextColor = enabled ? Color.White : Control.StandardColors.DisabledText,
            };
            name.Click += (_, __) => { if (enabled) checkbox.Checked = !checkbox.Checked; };

            void OnSettingChanged(object sender, ValueChangedEventArgs<bool> e)
            {
                if (checkbox.Checked != e.NewValue) checkbox.Checked = e.NewValue;
            }

            entry.SettingChanged += OnSettingChanged;
            return () => entry.SettingChanged -= OnSettingChanged;
        }

        private static void BuildKeyRow(Container row, SettingEntry<KeyBinding> entry, int controlX, bool enabled)
        {
            var box = new HotkeyBox(entry.Value)
            {
                Parent = row,
                KeyBindingName = entry.DisplayName, // the title of Blish HUD's window for choosing a key
                BasicTooltipText = $"{entry.Description}\n\nDouble-click to choose a key.",
                Location = new Point(controlX, (RowHeight - ControlHeight) / 2),
                Size = new Point(ControlWidth, ControlHeight),
                Enabled = enabled,
            };
            box.BindingChanged += (_, __) => GameService.Settings.Save(); // the binding changed in place, so save it now
        }

        private static Action BuildStringRow(Container row, SettingEntry<string> entry, int controlX, bool enabled)
        {
            var textBox = new TextBox
            {
                Parent = row,
                Text = entry.Value ?? "",
                BasicTooltipText = entry.Description,
                Location = new Point(controlX, (RowHeight - ControlHeight) / 2),
                Size = new Point(ControlWidth, ControlHeight),
                Enabled = enabled,
            };

            void Apply()
            {
                if (textBox.Text != entry.Value) entry.Value = textBox.Text;
            }

            textBox.EnterPressed += (_, __) => Apply();
            textBox.InputFocusChanged += (_, e) => { if (!e.Value) Apply(); };

            void OnSettingChanged(object sender, ValueChangedEventArgs<string> e)
            {
                if (!textBox.Focused && textBox.Text != e.NewValue) textBox.Text = e.NewValue ?? "";
            }

            entry.SettingChanged += OnSettingChanged;
            return () => entry.SettingChanged -= OnSettingChanged;
        }

        /// <summary>
        /// A text setting as a dropdown of <paramref name="choices"/>, its items listed again whenever one of the
        /// choices' <see cref="StringChoices.RefreshOn"/> settings changes. A value that isn't in the list shows as its
        /// own label until another is picked.
        /// </summary>
        private static Action BuildChoiceRow(Container row, SettingEntry<string> entry, StringChoices choices, int controlX, bool enabled)
        {
            var dropdown = new Dropdown
            {
                Parent = row,
                BasicTooltipText = entry.Description,
                Location = new Point(controlX, (RowHeight - ControlHeight) / 2),
                Size = new Point(ControlWidth, ControlHeight),
                Enabled = enabled,
            };
            var items = new List<(string value, string label)>();
            bool filling = false;

            string LabelOf(string value)
            {
                foreach (var item in items)
                    if (item.value == value) return item.label;
                return string.IsNullOrEmpty(value) ? "" : value;
            }

            void Fill()
            {
                filling = true;
                items.Clear();
                items.AddRange(choices.Items());
                dropdown.Items.Clear();
                foreach (var item in items) dropdown.Items.Add(item.label);
                string selected = LabelOf(entry.Value);
                if (selected != "" && !dropdown.Items.Contains(selected)) dropdown.Items.Add(selected);
                dropdown.SelectedItem = selected;
                filling = false;
            }

            Fill();
            dropdown.ValueChanged += (_, e) =>
            {
                if (filling) return;
                foreach (var item in items)
                    if (item.label == e.CurrentValue && item.value != entry.Value) entry.Value = item.value;
            };

            void OnSettingChanged(object sender, ValueChangedEventArgs<string> e)
            {
                string label = LabelOf(e.NewValue);
                if (dropdown.SelectedItem == label) return;
                if (!dropdown.Items.Contains(label)) Fill();
                else
                {
                    filling = true;
                    dropdown.SelectedItem = label;
                    filling = false;
                }
            }

            void OnRefresh(object sender, System.ComponentModel.PropertyChangedEventArgs e) => Fill();

            entry.SettingChanged += OnSettingChanged;
            foreach (var trigger in choices.RefreshOn) trigger.PropertyChanged += OnRefresh;
            return () =>
            {
                entry.SettingChanged -= OnSettingChanged;
                foreach (var trigger in choices.RefreshOn) trigger.PropertyChanged -= OnRefresh;
            };
        }

        private static Action BuildEnumRow<T>(Container row, SettingEntry<T> entry, int controlX, bool enabled) where T : struct, Enum
        {
            var values = (T[])Enum.GetValues(typeof(T));
            var dropdown = new Dropdown
            {
                Parent = row,
                BasicTooltipText = entry.Description,
                Location = new Point(controlX, (RowHeight - ControlHeight) / 2),
                Size = new Point(ControlWidth, ControlHeight),
                Enabled = enabled,
            };
            foreach (var value in values) dropdown.Items.Add(EnumLabel(value));
            dropdown.SelectedItem = EnumLabel(entry.Value);

            dropdown.ValueChanged += (_, e) =>
            {
                foreach (var value in values)
                    if (EnumLabel(value) == e.CurrentValue && !value.Equals(entry.Value)) entry.Value = value;
            };

            void OnSettingChanged(object sender, ValueChangedEventArgs<T> e)
            {
                string label = EnumLabel(e.NewValue);
                if (dropdown.SelectedItem != label) dropdown.SelectedItem = label;
            }

            entry.SettingChanged += OnSettingChanged;
            return () => entry.SettingChanged -= OnSettingChanged;
        }

        /// <summary>
        /// An enum value's label, by Humanizer as Blish HUD's own enum setting view: its [Description], else its name in
        /// words. Blish HUD also passes LetterCasing.Title, which in Humanizer 2.6 capitalises every word ("Show Or Hide
        /// Timers"); the descriptions are already in Title Case as the modules write labels, so they're shown as written.
        /// </summary>
        private static string EnumLabel<T>(T value) where T : struct, Enum => value.Humanize();

        private static void BuildButtons(FlowPanel group, (string text, string tooltip, Action click)[] buttons)
        {
            if (buttons == null) return;
            foreach (var (text, tooltip, click) in buttons)
            {
                // At least 160 wide, wider if its text needs it (Blish HUD's button text is its 14 px font, centred).
                int width = Math.Max(160, (int)Math.Ceiling(GameService.Content.DefaultFont14.MeasureString(text).Width) + 30);
                var button = new StandardButton { Parent = group, Text = text, BasicTooltipText = tooltip, Width = width };
                button.Click += (_, __) => click();
            }
        }

        private Action BuildIntRow(Container row, SettingEntry<int> entry, int controlX, bool enabled)
        {
            var range = entry.GetComplianceRequisite().OfType<IntRangeRangeComplianceRequisite>().FirstOrDefault();
            bool hasRange = range.MaxValue > range.MinValue;
            int min = hasRange ? range.MinValue : 0;
            int max = hasRange ? range.MaxValue : 100;

            var named = NamedValues.TryGetValue(entry, out var names) ? names : new Dictionary<int, string>();
            int extraBoxWidth = named.Count > 0 ? 40 : 0; // taken from the slider, so the row stays the same width
            string Text(int value) => named.TryGetValue(value, out string name) ? name : value.ToString();

            string tooltip = entry.Description;
            // Sliders with a step take only its values: "Auto, a value from 250 to 3000 in steps of 250".
            int step = SliderSettings.StepOf(entry);
            int Snap(int value) => SliderSettings.Snap(entry, Clamp(value, min, max));
            // Named ends are left out of the number range: "Every Update, a value from 7 to 365, or Never".
            int low = named.ContainsKey(min) ? min + step : min, high = named.ContainsKey(max) ? max - step : max;
            var choices = new List<string>();
            if (named.TryGetValue(min, out string minName)) choices.Add(minName);
            choices.Add(step > 1 ? $"a value from {low} to {high} in steps of {step}" : $"a value from {low} to {high}");
            choices.AddRange(named.Where(n => n.Key != min && n.Key != max).Select(n => $"{n.Value} ({n.Key})"));
            if (named.TryGetValue(max, out string maxName)) choices.Add(maxName);
            string typeHint = choices.Count == 1 ? $"Type {choices[0]}, then press Enter."
                : $"Type {string.Join(", ", choices.Take(choices.Count - 1))} or {choices.Last()}, then press Enter.";

            // The slider and its box fill the control column; the Default button sits just right of it.
            var trackBar = new TrackBar
            {
                Parent = row,
                MinValue = min,
                MaxValue = max,
                Value = Clamp(entry.Value, min, max),
                BasicTooltipText = tooltip,
                Location = new Point(controlX, (RowHeight - 16) / 2),
                Width = ControlWidth - 10 - ValueBoxWidth - extraBoxWidth,
                Enabled = enabled,
            };

            var valueBox = new TextBox
            {
                Parent = row,
                Text = Text(entry.Value),
                BasicTooltipText = $"{tooltip}\n\n{typeHint}",
                Location = new Point(trackBar.Right + 10, (RowHeight - ControlHeight) / 2),
                Size = new Point(ValueBoxWidth + extraBoxWidth, ControlHeight),
                HorizontalAlignment = HorizontalAlignment.Center,
                Enabled = enabled,
            };

            int? defaultValue = SliderSettings.DefaultOf(entry);
            StandardButton defaultButton = null;
            if (defaultValue != null)
            {
                defaultButton = new StandardButton
                {
                    Parent = row,
                    Text = "Default",
                    BasicTooltipText = $"Set it back to the default, {Text(defaultValue.Value)}.",
                    Location = new Point(valueBox.Right + 6, (RowHeight - ControlHeight) / 2),
                    Size = new Point(DefaultButtonWidth, ControlHeight),
                    Enabled = enabled && entry.Value != defaultValue.Value,
                };
                defaultButton.Click += (_, __) => entry.Value = defaultValue.Value;
            }

            void ApplyTyped()
            {
                string text = valueBox.Text.Trim();
                var match = named.FirstOrDefault(n => string.Equals(text, n.Value, StringComparison.OrdinalIgnoreCase));
                if (match.Value != null) entry.Value = match.Key;
                else if (int.TryParse(text, out int typed)) entry.Value = Snap(typed);
                valueBox.Text = Text(entry.Value); // also puts back the old value after invalid input
            }

            trackBar.ValueChanged += (_, e) =>
            {
                int value = Snap((int)Math.Round(e.Value));
                // Held on its step while dragged, so it moves in notches.
                if (step > 1 && Math.Abs(trackBar.Value - value) > 0.001f) trackBar.Value = value;
                if (value != entry.Value) entry.Value = value;
            };
            valueBox.EnterPressed += (_, __) => ApplyTyped();
            valueBox.InputFocusChanged += (_, e) => { if (!e.Value) ApplyTyped(); };

            void OnSettingChanged(object sender, ValueChangedEventArgs<int> e)
            {
                if ((int)Math.Round(trackBar.Value) != e.NewValue) trackBar.Value = Clamp(e.NewValue, min, max);
                if (!valueBox.Focused) valueBox.Text = Text(e.NewValue);
                if (defaultButton != null) defaultButton.Enabled = enabled && e.NewValue != defaultValue.Value;
            }

            entry.SettingChanged += OnSettingChanged;
            return () => entry.SettingChanged -= OnSettingChanged;
        }

        private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));

        protected override void Unload()
        {
            // Settings outlive this view; don't let them keep its controls alive.
            foreach (var unsubscribe in _unsubscribe) unsubscribe();
            _unsubscribe.Clear();
        }

        /// <summary>
        /// A collapsible group's heading: Blish HUD's accordion arrow (pointing down while open, right while shut, as its
        /// panels turn it) and the title in the headings' colour, lighter under the mouse. Click it to open or shut.
        /// </summary>
        private sealed class GroupHeader : Container
        {
            private const int ArrowSize = 22;
            private readonly AsyncTexture2D _arrow = AsyncTexture2D.FromAssetId(155953);

            public string Text { get; set; } = "";
            public bool Expanded { get; set; }

            public GroupHeader()
            {
                WidthSizingMode = SizingMode.Fill;
            }

            public override void PaintBeforeChildren(SpriteBatch spriteBatch, Rectangle bounds)
            {
                var origin = new Vector2(_arrow.Width / 2f, _arrow.Height / 2f);
                var arrowBounds = new Rectangle(ArrowSize / 2, Height / 2, ArrowSize, ArrowSize); // placed by its centre
                spriteBatch.DrawOnCtrl(this, _arrow, arrowBounds, null, Color.White, Expanded ? 0 : -MathHelper.PiOver2, origin);
                var text = new Rectangle(ArrowSize + 2, 0, Math.Max(0, Width - ArrowSize - 2), Height);
                spriteBatch.DrawStringOnCtrl(this, Text, GameService.Content.DefaultFont16, text,
                    MouseOver ? Color.White : ContentService.Colors.ColonialWhite, false, HorizontalAlignment.Left, VerticalAlignment.Middle);
            }
        }

        /// <summary>
        /// Blish HUD's key binding box without its name part (the name is the row's label, in the names' column):
        /// double-click it to choose a key. Greyed out, and not clickable, while disabled.
        /// </summary>
        private sealed class HotkeyBox : KeybindingAssigner
        {
            public HotkeyBox(KeyBinding binding) : base(binding)
            {
                NameWidth = 0;
            }

            protected override void OnClick(MouseEventArgs e)
            {
                if (Enabled) base.OnClick(e);
            }

            protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
            {
                var box = new Rectangle(0, 0, Width, Height);
                spriteBatch.DrawOnCtrl(this, ContentService.Textures.Pixel, box, Color.White * (Enabled && MouseOver ? 0.20f : 0.15f));
                // The key, centred, as Blish HUD's own box draws it: over a 1 px shadow.
                string text = KeyBinding.GetBindingDisplayText();
                var font = GameService.Content.DefaultFont14;
                spriteBatch.DrawStringOnCtrl(this, text, font, box.OffsetBy(1, 1), Color.Black, false, HorizontalAlignment.Center);
                spriteBatch.DrawStringOnCtrl(this, text, font, box, Enabled ? Color.White : Control.StandardColors.DisabledText, false, HorizontalAlignment.Center);
            }
        }
    }
}
