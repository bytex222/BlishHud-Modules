using System;
using System.Linq;
using Blish_HUD;
using Blish_HUD.Content;
using Blish_HUD.Controls;
using Bytex.InventoryCleanup.Advice;
using Bytex.ModuleShared;
using Microsoft.Xna.Framework;

namespace Bytex.InventoryCleanup.UI
{
    /// <summary>
    /// The items whose advice the player chose (Always Keep, Set Advice), in the settings window's Kept Items tab, each
    /// with a button to go back to the module's own advice.
    /// </summary>
    internal sealed class KeptItemsList
    {
        private const int RowHeight = 32;

        private readonly Overrides _overrides;
        private readonly Func<int, AsyncTexture2D> _iconOf;
        private readonly FlowPanel _list;

        private KeptItemsList(Container parent, Overrides overrides, Func<int, AsyncTexture2D> iconOf)
        {
            _overrides = overrides;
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
            _overrides.Changed += Fill;
            _list.Disposed += (_, __) => _overrides.Changed -= Fill;
        }

        public static void Build(Container parent, Overrides overrides, Func<int, AsyncTexture2D> iconOf) =>
            _ = new KeptItemsList(parent, overrides, iconOf);

        private void Fill()
        {
            foreach (var child in _list.Children.ToArray()) child.Dispose();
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

            foreach (var (id, name, advice) in chosen)
            {
                var row = new Panel { Parent = _list, Width = _list.Width, Height = RowHeight, ShowTint = true };
                int left = 4;
                var icon = _iconOf(id);
                if (icon != null)
                {
                    _ = new Image(icon) { Parent = row, Location = new Point(4, 2), Size = new Point(RowHeight - 4, RowHeight - 4) };
                    left = RowHeight + 6;
                }
                _ = new Label
                {
                    Parent = row, Location = new Point(left, 0), Size = new Point(row.Width - left - 330, RowHeight),
                    Text = name, Font = GameService.Content.DefaultFont16, VerticalAlignment = VerticalAlignment.Middle,
                };
                _ = new Label
                {
                    Parent = row, Location = new Point(row.Width - 320, 0), Size = new Point(170, RowHeight),
                    Text = Advices.Label(advice), TextColor = Advices.ColorOf(advice), VerticalAlignment = VerticalAlignment.Middle,
                };
                var reset = new StandardButton
                {
                    Parent = row, Location = new Point(row.Width - 145, 2), Width = 140, Text = "Reset Advice",
                    BasicTooltipText = $"Go back to the module's own advice for {name}.",
                };
                int itemId = id;
                reset.Click += (_, __) => _overrides.Remove(itemId);
            }
        }
    }
}
