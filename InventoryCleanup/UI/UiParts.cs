using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Blish_HUD;
using Blish_HUD.Controls;
using Bytex.ModuleShared;
using Microsoft.Xna.Framework;

namespace Bytex.InventoryCleanup.UI
{
    /// <summary>Small pieces the window, its Search and the Kept Items tab share.</summary>
    internal static class UiParts
    {
        private static readonly Logger Logger = Logger.GetLogger(typeof(UiParts));

        // Blish HUD's dropdown leaves 5 px left of the text, and its arrow (16 px) and margins right of it.
        private const int DropdownChrome = 42;
        // A label and the dropdown after it, on a row of their own.
        private const int RowHeight = 30, LabelWidth = 60, DropdownLeft = 64, DropdownTop = 3;

        /// <summary>A right-click menu entry that runs the action.</summary>
        public static ContextMenuStripItem MenuItem(string text, Action action, string tooltip)
        {
            var item = new ContextMenuStripItem(text) { BasicTooltipText = tooltip };
            item.Click += (_, __) => action();
            return item;
        }

        /// <summary>Runs the action once the current event is done (it may dispose the control that raised it), unless unloaded by then.</summary>
        public static void Later(Action action) =>
            GameService.Overlay.QueueMainThreadUpdate(_ =>
            {
                if (!ModuleLifetime.Ended) action();
            });

        /// <summary>Opens a web page in the player's browser; says so if it can't.</summary>
        public static void OpenUrl(string url)
        {
            try
            {
                Process.Start(url);
            }
            catch (Exception ex)
            {
                Notify.Warning(InventoryCleanupModule.ModuleName, "Couldn't open the browser.");
                Logger.Warn(ex, url);
            }
        }

        /// <summary>
        /// A dropdown's width for its longest entry (Blish HUD's cuts off text that doesn't fit), at least
        /// <paramref name="min"/> and at most <paramref name="max"/>.
        /// </summary>
        public static int DropdownWidth(IEnumerable<string> items, int min, int max)
        {
            var font = GameService.Content.DefaultFont14;
            int widest = items.Select(i => (int)Math.Ceiling(font.MeasureString(i ?? "").Width)).DefaultIfEmpty(0).Max();
            return Math.Min(max, Math.Max(min, widest + DropdownChrome));
        }

        /// <summary>"View:" or "Show:" and a dropdown after it, on a row of their own at the top of a view.</summary>
        public static ScrollingDropdown LabelledDropdown(Container parent, string label, int rowWidth, int dropdownWidth, string tooltip)
        {
            var row = new Panel { Parent = parent, Width = rowWidth, Height = RowHeight };
            _ = new Label
            {
                Parent = row, Location = Point.Zero, Size = new Point(LabelWidth, RowHeight), Text = label,
                Font = GameService.Content.DefaultFont16, VerticalAlignment = VerticalAlignment.Middle,
            };
            return new ScrollingDropdown
            {
                Parent = row, Location = new Point(DropdownLeft, DropdownTop), Width = dropdownWidth, BasicTooltipText = tooltip,
            };
        }

        /// <summary>
        /// Copies text to the clipboard; the window says so (<paramref name="copied"/>), or Blish HUD's notification
        /// says it failed.
        /// </summary>
        public static async void Copy(string text, Action copied)
        {
            try
            {
                if (await ClipboardUtil.WindowsClipboardService.SetTextAsync(text ?? "")) Later(copied);
                else Notify.Warning(InventoryCleanupModule.ModuleName, "Couldn't copy to the clipboard.");
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Couldn't copy to the clipboard.");
                Notify.Warning(InventoryCleanupModule.ModuleName, "Couldn't copy to the clipboard.");
            }
        }
    }
}
