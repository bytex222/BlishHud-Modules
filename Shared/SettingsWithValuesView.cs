using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Blish_HUD;
using Humanizer;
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
    /// A titled, collapsible group of settings, with optional buttons below them.
    /// With a null title the settings are laid out in the page itself, with no box (a tab's main settings).
    /// </summary>
    internal sealed class SettingsSection
    {
        public string Title { get; }
        public IReadOnlyList<SettingEntry> Entries { get; }
        public (string text, string tooltip, Action click)[] Buttons { get; }
        /// <summary>Optional: adds controls of the module's own after the settings, before the buttons.</summary>
        public Action<FlowPanel> BuildExtra { get; set; }

        public SettingsSection(string title, IEnumerable<SettingEntry> entries, params (string text, string tooltip, Action click)[] buttons)
        {
            Title = title;
            Entries = entries.ToList();
            Buttons = buttons;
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
            int widest = sections.SelectMany(section => Shown(section.Entries))
                .Where(entry => !(entry is SettingEntry<bool>))
                .Select(NameWidth).DefaultIfEmpty(0).Max();
            _controlX = Math.Max(ControlColumn, widest + NameGap);

            foreach (var section in sections)
            {
                var group = new SectionPanel { Parent = flow, Heading = section.Title };
                KeepWidth(flow, group, 30); // the outer padding each side, clear of the scrollbar
                BuildEntries(group, section.Entries);
                section.BuildExtra?.Invoke(group);
                BuildButtons(group, section.Buttons);
            }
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

        /// <summary>The settings that get a row: hidden sub-collections hold values the module saves itself.</summary>
        private static IEnumerable<SettingEntry> Shown(IEnumerable<SettingEntry> entries) =>
            entries.Where(e => e.SessionDefined && !(e is SettingEntry<SettingCollection> sub && !sub.Value.RenderInUi));

        /// <summary>A setting's name as its row shows it: "Name:", as the game's Options window does.</summary>
        private static string Name(SettingEntry entry) => (entry.DisplayName ?? "") + ":";

        /// <summary>A setting's name's width in UI units, as its label draws it (Blish HUD's usual font).</summary>
        private static int NameWidth(SettingEntry entry) =>
            (int)Math.Ceiling(GameService.Content.DefaultFont16.MeasureString(Name(entry)).Width);

        private void BuildEntries(FlowPanel group, IEnumerable<SettingEntry> entries)
        {
            foreach (var entry in Shown(entries))
            {
                // Each row sits in its own holder so it can be rebuilt in place when the setting is disabled or enabled.
                var holder = new Panel
                {
                    Parent = group,
                    WidthSizingMode = SizingMode.Fill,
                    HeightSizingMode = SizingMode.AutoSize,
                };
                // The row's own handlers, let go of when it's rebuilt, so they don't pile up while the view is open.
                Action unsubscribeRow = BuildRow(holder, entry, _controlX);

                void OnDisabledChanged(SettingEntry changed)
                {
                    if (changed != entry) return;
                    unsubscribeRow?.Invoke();
                    foreach (var child in holder.Children.ToList()) child.Dispose();
                    unsubscribeRow = BuildRow(holder, entry, _controlX);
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
                    return BuildStringRow(row, stringEntry, controlX, enabled);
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
                var button = new StandardButton { Parent = group, Text = text, BasicTooltipText = tooltip, Width = 160 };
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
            // Named ends are left out of the number range: "Every Update, a value from 7 to 365, or Never".
            int low = named.ContainsKey(min) ? min + 1 : min, high = named.ContainsKey(max) ? max - 1 : max;
            var choices = new List<string>();
            if (named.TryGetValue(min, out string minName)) choices.Add(minName);
            choices.Add($"a value from {low} to {high}");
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
                else if (int.TryParse(text, out int typed)) entry.Value = Clamp(typed, min, max);
                valueBox.Text = Text(entry.Value); // also puts back the old value after invalid input
            }

            trackBar.ValueChanged += (_, e) =>
            {
                int value = (int)Math.Round(e.Value);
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
