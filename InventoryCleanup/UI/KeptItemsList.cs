using System;
using System.Collections.Generic;
using System.Linq;
using Blish_HUD;
using Blish_HUD.Content;
using Blish_HUD.Controls;
using Bytex.InventoryCleanup.Advice;
using Bytex.InventoryCleanup.Data;
using Bytex.ModuleShared;
using Microsoft.Xna.Framework;

namespace Bytex.InventoryCleanup.UI
{
    /// <summary>
    /// The items whose advice the player chose (Always Keep, Set Advice), in the settings window's Kept Items tab, each
    /// with its advice to change and a button to go back to the module's own advice.
    /// </summary>
    internal sealed class KeptItemsList
    {
        private const int RowHeight = 32, IconInset = 2, TextGap = 6;
        private const int AdviceWidth = 180, ResetWidth = 140, ColumnGap = 8;
        // Blish HUD's dropdown's and button's own heights, centred in the row.
        private const int DropdownHeight = 27, ButtonHeight = 26;

        private readonly Overrides _overrides;
        private readonly CleanupLoader _loader;
        private readonly Func<int, AsyncTexture2D> _iconOf;
        private readonly FlowPanel _list;
        // Whether a row went without its icon (the item data hadn't loaded): filled again once it has.
        private bool _missingIcons;
        // The tab was closed: the list is disposed.
        private bool _gone;

        private KeptItemsList(Container parent, Overrides overrides, CleanupLoader loader, Func<int, AsyncTexture2D> iconOf)
        {
            _overrides = overrides;
            _loader = loader;
            _iconOf = iconOf;
            _list = new FlowPanel
            {
                Parent = parent,
                Width = parent.ContentRegion.Width - 10,
                HeightSizingMode = SizingMode.AutoSize,
                FlowDirection = ControlFlowDirection.SingleTopToBottom,
                ControlPadding = new Vector2(0, 4),
            };
            Fill();
            SettingsWithValuesView.FollowWidth(parent, _list, 10, Fill); // stretches with the settings window
            _overrides.Changed += Overrides_Changed;
            if (_loader != null) _loader.ResultChanged += Loader_ResultChanged;
            _list.Disposed += (_, __) =>
            {
                _gone = true;
                _overrides.Changed -= Overrides_Changed;
                if (_loader != null) _loader.ResultChanged -= Loader_ResultChanged;
            };
        }

        public static void Build(Container parent, Overrides overrides, CleanupLoader loader, Func<int, AsyncTexture2D> iconOf) =>
            _ = new KeptItemsList(parent, overrides, loader, iconOf);

        // Filled again after the change's own event: a row's dropdown or button may have raised it, and filling disposes it.
        private void Overrides_Changed() => UiParts.Later(() => { if (!_gone) Fill(); });

        private void Loader_ResultChanged()
        {
            if (_missingIcons && !_gone) Fill();
        }

        private void Fill()
        {
            foreach (var child in _list.Children.ToArray()) child.Dispose();
            _missingIcons = false;
            var chosen = _overrides.All();
            if (chosen.Count == 0)
            {
                _ = new Label
                {
                    Parent = _list, Width = _list.Width, AutoSizeHeight = true, WrapText = true, TextColor = Color.LightGray,
                    Text = "None yet. Right-click an item in the Inventory Cleanup window and choose Always Keep or Set Advice to choose its advice yourself.",
                };
                return;
            }

            var choices = Advices.Actions.Concat(new[] { AdviceKind.Keep }).ToList();
            foreach (var (id, name, advice) in chosen)
            {
                var row = new Panel { Parent = _list, Width = _list.Width, Height = RowHeight, ShowTint = true };
                int resetLeft = row.Width - ResetWidth - IconInset * 2;
                int adviceLeft = resetLeft - ColumnGap - AdviceWidth;
                int left = IconInset * 2;
                var icon = _iconOf(id);
                if (icon != null)
                {
                    _ = new Image(icon) { Parent = row, Location = new Point(IconInset * 2, IconInset), Size = new Point(RowHeight - IconInset * 2, RowHeight - IconInset * 2) };
                    left = RowHeight + TextGap;
                }
                else _missingIcons = true;
                _ = new Label
                {
                    Parent = row, Location = new Point(left, 0), Size = new Point(Math.Max(0, adviceLeft - left - ColumnGap), RowHeight),
                    Text = name, Font = GameService.Content.DefaultFont16, VerticalAlignment = VerticalAlignment.Middle,
                };

                int itemId = id;
                string itemName = name;
                var dropdown = new ScrollingDropdown
                {
                    Parent = row, Location = new Point(adviceLeft, (RowHeight - DropdownHeight) / 2), Width = AdviceWidth,
                    BasicTooltipText = $"The advice for {name}, wherever you have it.",
                };
                foreach (var each in choices) dropdown.Items.Add(Advices.Label(each));
                if (!choices.Contains(advice)) dropdown.Items.Add(Advices.Label(advice));
                dropdown.SelectedItem = Advices.Label(advice);
                dropdown.ValueChanged += (_, e) =>
                {
                    var picked = choices.FirstOrDefault(c => Advices.Label(c) == e.CurrentValue);
                    if (Advices.Label(picked) != e.CurrentValue || picked == advice) return;
                    _overrides.Set(itemId, itemName, picked);
                };

                var reset = new StandardButton
                {
                    Parent = row, Location = new Point(resetLeft, (RowHeight - ButtonHeight) / 2), Width = ResetWidth, Text = "Reset Advice",
                    BasicTooltipText = $"Go back to the module's own advice for {name}.",
                };
                reset.Click += (_, __) => _overrides.Remove(itemId);
            }
        }
    }
}
