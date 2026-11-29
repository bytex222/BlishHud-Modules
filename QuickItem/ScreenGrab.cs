using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Bytex.ModuleShared;

namespace Bytex.QuickItem
{
    /// <summary>
    /// Screenshots of the game's client area, through the shared <see cref="WindowCapture"/>: preferably the game
    /// window's own picture, without anything drawn over it, or else a copy of the screen there, which includes Blish
    /// HUD's overlay. Also decodes and saves images.
    /// </summary>
    internal static class ScreenGrab
    {
        /// <summary>The game's client area in screen pixels.</summary>
        public static bool TryGetClientArea(IntPtr window, out Rectangle area)
        {
            area = Rectangle.Empty;
            if (!Gw2Window.TryGetClientArea(window, out var client)) return false;
            area = new Rectangle(client.X, client.Y, client.Width, client.Height);
            return true;
        }

        /// <summary>
        /// The game window's own picture of its client area: only the game, without Blish HUD or anything else on top.
        /// Null if Windows couldn't provide it, or gave back a blank (all one colour) picture, as it can for some
        /// DirectX windows.
        /// </summary>
        public static BgraImage CaptureWindow(IntPtr window, Rectangle clientArea)
        {
            var pixels = WindowCapture.FromWindow(window, clientArea);
            return pixels == null ? null : new BgraImage(clientArea.Width, clientArea.Height, pixels);
        }

        /// <summary>A copy of the screen over the area: everything that's drawn there, Blish HUD included.</summary>
        public static BgraImage Capture(Rectangle area)
        {
            var pixels = WindowCapture.FromScreen(area) ?? throw new AbortException("Couldn't take a picture of the screen.");
            return new BgraImage(area.Width, area.Height, pixels);
        }

        /// <summary>Decodes an image file (the item icons are PNGs).</summary>
        public static BgraImage Decode(byte[] file)
        {
            using (var stream = new MemoryStream(file))
            using (var decoded = new Bitmap(stream))
            using (var bitmap = new Bitmap(decoded.Width, decoded.Height, PixelFormat.Format32bppArgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    graphics.DrawImage(decoded, 0, 0, decoded.Width, decoded.Height);
                }
                var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int rowBytes = bitmap.Width * 4;
                    var pixels = new byte[rowBytes * bitmap.Height];
                    for (int y = 0; y < bitmap.Height; y++)
                        Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * rowBytes, rowBytes);
                    return new BgraImage(bitmap.Width, bitmap.Height, pixels);
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }
            }
        }

        /// <summary>Saves a screenshot as PNG with a box around where the icon was best matched, for Save Search Screenshots.</summary>
        public static void SaveWithMatch(BgraImage image, IconMatch? match, string path)
        {
            using (var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb))
            {
                var data = bitmap.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                for (int y = 0; y < image.Height; y++)
                    Marshal.Copy(image.Pixels, y * image.Width * 4, data.Scan0 + y * data.Stride, image.Width * 4);
                bitmap.UnlockBits(data);

                if (match is IconMatch m)
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                    using (var pen = new Pen(Color.Red, 3))
                    using (var font = new Font("Arial", 14))
                    {
                        graphics.DrawRectangle(pen, m.X - m.Size / 2, m.Y - m.Size / 2, m.Size, m.Size);
                        graphics.DrawString($"score {m.Score:F3}", font, Brushes.Red, m.X - m.Size / 2, m.Y + m.Size / 2 + 2);
                    }
                }
                bitmap.Save(path, ImageFormat.Png);
            }
        }
    }
}
