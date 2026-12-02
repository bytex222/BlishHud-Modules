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

        /// <summary>
        /// Saves both pictures in <paramref name="directory"/>, keeping the newest <paramref name="keep"/> files. The
        /// slots found are framed (red: empty, green: marked, grey: not marked, yellow: unseen), with what was found
        /// written at the top. Failures are logged. Run it off the update thread: encoding takes a while.
        /// </summary>
        public static void Save(string directory, BgraImage image, InventorySpot spot, SlotGridOnScreen grid,
            HashSet<Rectangle> marked, string what, int keep)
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
                        graphics.DrawRectangle(Pens.Yellow, spot.EmblemX - spot.EmblemSize / 2, spot.EmblemY - spot.EmblemSize / 2, spot.EmblemSize, spot.EmblemSize);
                        string text = $"{what}; slot {spot.Slot} px, first slot at {spot.X},{spot.Y}";
                        if (grid != null)
                        {
                            text += $"; frame {grid.Frame} px, pitch {grid.Pitch:F2} px, {grid.Rows.Count} rows, {grid.Columns} columns, {marked.Count} marked";
                            for (int r = 0; r < grid.Rows.Count; r++)
                                for (int c = 0; c < grid.Rows[r].Count; c++)
                                {
                                    var bounds = grid.SlotBounds(r, c);
                                    var pen = !grid.Rows[r].Seen[c] ? Pens.Yellow : grid.Rows[r].Empty[c] ? Pens.Red : marked.Contains(bounds) ? Pens.Lime : Pens.Gray;
                                    graphics.DrawRectangle(pen, bounds);
                                }
                        }
                        graphics.FillRectangle(Brushes.Black, 0, 0, image.Width, 24);
                        graphics.DrawString(text, font, Brushes.White, 4, 2);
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
