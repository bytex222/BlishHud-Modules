using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Blish_HUD;
using Bytex.ModuleShared;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>
    /// Save Inventory Screenshots: a look's picture with what was found drawn on it, for tuning the slot reading and for
    /// players' reports, and the picture as captured, so the reading can be tried again on it outside the game.
    /// </summary>
    internal static class InventoryScreenshot
    {
        private static readonly Logger Logger = Logger.GetLogger(typeof(InventoryScreenshot));

        /// <summary>A window in the picture: its emblem and each of its grids, with the slots marked and what was found.</summary>
        public sealed class Part
        {
            public string Name;
            public Rectangle Emblem;
            public List<(SlotGridOnScreen grid, HashSet<Rectangle> marked, string what)> Panes;
            /// <summary>A list's rows' icons and which were marked, and what was found; null for a window with grids.</summary>
            public List<Rectangle> ListIcons;
            public HashSet<Rectangle> ListMarked;
            public string ListText;
            /// <summary>The button the overlay's buttons go by, where it was found.</summary>
            public Rectangle? Button;
        }

        /// <summary>
        /// Saves both pictures in <paramref name="directory"/>, keeping the newest <paramref name="keep"/> files. Each
        /// window's emblem and the slots found are framed (red: empty, green: marked, grey: not marked, yellow: unseen),
        /// with what was found written at the top, a line per grid. Failures are logged. Run it off the update thread:
        /// encoding takes a while.
        /// </summary>
        public static void Save(string directory, BgraImage image, List<Part> parts, int keep)
        {
            try
            {
                Directory.CreateDirectory(directory);
                using (var bitmap = image.ToBitmap())
                {
                    // The picture as captured too, so the reading can be tried again on it without the frames drawn here.
                    string stamp = $"{DateTime.Now:yyyy-MM-dd HH-mm-ss}";
                    bitmap.Save(Path.Combine(directory, $"{stamp} inventory raw.png"), ImageFormat.Png);
                    using (var graphics = Graphics.FromImage(bitmap))
                    using (var font = new Font("Arial", 14))
                    {
                        var lines = new List<string>();
                        foreach (var part in parts)
                        {
                            graphics.DrawRectangle(Pens.Yellow, part.Emblem);
                            if (part.Button is Rectangle button) graphics.DrawRectangle(Pens.Cyan, button);
                            if (part.ListText != null)
                            {
                                foreach (var icon in part.ListIcons ?? new List<Rectangle>())
                                    graphics.DrawRectangle(part.ListMarked != null && part.ListMarked.Contains(icon) ? Pens.Lime : Pens.Gray, icon);
                                lines.Add($"{part.Name}, {part.ListText}");
                            }
                            foreach (var (grid, marked, what) in part.Panes)
                            {
                                string text = $"{part.Name}, {what}";
                                if (grid != null)
                                {
                                    text += $"; frame {grid.Frame} px, pitch {grid.Pitch:F2} px, {grid.Rows.Count} rows, {grid.Columns} columns";
                                    for (int r = 0; r < grid.Rows.Count; r++)
                                        for (int c = 0; c < grid.Rows[r].Count; c++)
                                        {
                                            var bounds = grid.SlotBounds(r, c);
                                            var pen = !grid.Rows[r].Seen[c] ? Pens.Yellow : grid.Rows[r].Empty[c] ? Pens.Red : marked.Contains(bounds) ? Pens.Lime : Pens.Gray;
                                            graphics.DrawRectangle(pen, bounds);
                                        }
                                }
                                lines.Add(text);
                            }
                        }
                        const int lineHeight = 22;
                        graphics.FillRectangle(Brushes.Black, 0, 0, image.Width, lines.Count * lineHeight + 2);
                        for (int i = 0; i < lines.Count; i++) graphics.DrawString(lines[i], font, Brushes.White, 4, 2 + i * lineHeight);
                    }
                    bitmap.Save(Path.Combine(directory, $"{stamp} inventory.png"), ImageFormat.Png);
                }
                foreach (var old in new DirectoryInfo(directory).GetFiles("*.png").OrderByDescending(f => f.Name).Skip(keep))
                    old.Delete();
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Couldn't save the inventory screenshot.");
                Blocked.Check(ex, directory);
            }
        }
    }
}
