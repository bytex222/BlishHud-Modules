using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using Blish_HUD;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// Pictures of the game, as BGRA bytes (rows of width × 4, alpha 255): the game window's own picture, which has
    /// nothing of Blish HUD or anything else drawn over it, or else a copy of the screen, which has everything on top.
    /// Blish HUD has no screen capture of its own. Used by Instant Inventory Items (finding items) and by Copy Item Name and Item
    /// Destruction (the clicked icon's picture); each module compiles its own copy, so each keeps its own
    /// <see cref="UseWindow"/>.
    /// </summary>
    internal static class WindowCapture
    {
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);

        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }

        // Also renders DirectX content (Windows 8.1 and later), which a plain PrintWindow leaves black.
        private const uint PwRenderFullContent = 2;

        // After this many failed or blank window pictures in a row, the screen is copied instead for the session.
        private const int MaxFailuresInARow = 3;
        private static int _failuresInARow;

        private static readonly Logger Log = Logger.GetLogger(typeof(WindowCapture));

        /// <summary>
        /// Whether the window's own picture is worth asking for: false for the rest of the session once it has failed
        /// or come back blank three times in a row (Windows can't picture some DirectX windows), so callers copy the
        /// screen instead.
        /// </summary>
        public static bool UseWindow => Volatile.Read(ref _failuresInARow) < MaxFailuresInARow;

        /// <summary>
        /// The screen area (screen pixels) from the game window's own picture; parts outside the window are black.
        /// Null if Windows couldn't give the picture or the window's client area in it is blank (all one colour), as a
        /// failed picture is and a game frame never is. That counts towards <see cref="UseWindow"/>.
        /// </summary>
        public static byte[] FromWindow(IntPtr window, Rectangle area)
        {
            if (area.Width <= 0 || area.Height <= 0) return null;
            var pixels = new byte[area.Width * area.Height * 4];
            return FromWindowInto(window, area, pixels, area.Width, Point.Empty) ? pixels : null;
        }

        /// <summary>
        /// As <see cref="FromWindow"/>, but copied into <paramref name="into"/>, a picture <paramref name="intoWidth"/>
        /// pixels wide, with the area's top left at <paramref name="at"/>, instead of a new array: for a caller that
        /// pictures the game several times a second, so the garbage collector isn't kept busy with large arrays. False
        /// if it failed, with the part of <paramref name="into"/> it would have filled left as it was or partly written.
        /// </summary>
        public static bool FromWindowInto(IntPtr window, Rectangle area, byte[] into, int intoWidth, Point at)
        {
            bool ok = Picture(window, area, into, intoWidth, at);
            if (ok) Interlocked.Exchange(ref _failuresInARow, 0);
            else if (Interlocked.Increment(ref _failuresInARow) == MaxFailuresInARow)
                Log.Info("The game window's own picture keeps coming back blank; copying the screen instead from now on.");
            return ok;
        }

        /// <summary>A copy of the screen over the area: everything that's drawn there, Blish HUD included. Null if it failed (the screen is locked, say).</summary>
        public static byte[] FromScreen(Rectangle area)
        {
            if (area.Width <= 0 || area.Height <= 0) return null;
            var pixels = new byte[area.Width * area.Height * 4];
            return FromScreenInto(area, pixels, area.Width, Point.Empty) ? pixels : null;
        }

        /// <summary>As <see cref="FromScreen"/>, copied into a picture of the caller's, as <see cref="FromWindowInto"/>.</summary>
        public static bool FromScreenInto(Rectangle area, byte[] into, int intoWidth, Point at)
        {
            if (area.Width <= 0 || area.Height <= 0 || !Fits(area.Size, into, intoWidth, at)) return false;
            try
            {
                using (var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb))
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                        graphics.CopyFromScreen(area.X, area.Y, 0, 0, area.Size, CopyPixelOperation.SourceCopy);
                    var data = bitmap.LockBits(new Rectangle(0, 0, area.Width, area.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        for (int row = 0; row < area.Height; row++)
                            Marshal.Copy(data.Scan0 + row * data.Stride, into, ((at.Y + row) * intoWidth + at.X) * 4, area.Width * 4);
                    }
                    finally
                    {
                        bitmap.UnlockBits(data);
                    }
                }
                Opaque(into, intoWidth, new Rectangle(at, area.Size));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Whether an area of this size fits in the picture at that place.</summary>
        private static bool Fits(Size size, byte[] into, int intoWidth, Point at) =>
            into != null && intoWidth > 0 && at.X >= 0 && at.Y >= 0 && at.X + size.Width <= intoWidth
            && (long)((at.Y + size.Height) * intoWidth) * 4 <= into.Length;

        private static bool Picture(IntPtr window, Rectangle area, byte[] into, int intoWidth, Point at)
        {
            if (area.Width <= 0 || area.Height <= 0 || !Fits(area.Size, into, intoWidth, at)) return false;
            if (window == IntPtr.Zero || !GetWindowRect(window, out var rect)) return false;
            if (!Gw2Window.TryGetClientArea(window, out var client)) return false;
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return false;
            try
            {
                using (var whole = new Bitmap(width, height, PixelFormat.Format32bppArgb))
                {
                    using (var graphics = Graphics.FromImage(whole))
                    {
                        IntPtr hdc = graphics.GetHdc();
                        try
                        {
                            if (!PrintWindow(window, hdc, PwRenderFullContent)) return false;
                        }
                        finally
                        {
                            graphics.ReleaseHdc(hdc);
                        }
                    }

                    var picture = new Rectangle(0, 0, width, height);
                    var data = whole.LockBits(picture, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        // The picture covers the whole window, frame included; only the client area is the game. A
                        // failed picture can have a frame drawn round a black client area, so that's what's checked.
                        var clientInPicture = Rectangle.Intersect(
                            new Rectangle(client.X - rect.Left, client.Y - rect.Top, client.Width, client.Height), picture);
                        if (clientInPicture.Width <= 0 || clientInPicture.Height <= 0 || IsBlank(data, clientInPicture)) return false;

                        // The area in the window's picture, and the part of it that's inside the window; outside it
                        // is black.
                        var wanted = new Rectangle(area.X - rect.Left, area.Y - rect.Top, area.Width, area.Height);
                        var inside = Rectangle.Intersect(wanted, picture);
                        if (inside != wanted)
                            for (int row = 0; row < area.Height; row++)
                                Array.Clear(into, ((at.Y + row) * intoWidth + at.X) * 4, area.Width * 4);
                        for (int row = inside.Top; row < inside.Bottom; row++)
                            Marshal.Copy(data.Scan0 + row * data.Stride + inside.Left * 4, into,
                                ((at.Y + row - wanted.Top) * intoWidth + at.X + inside.Left - wanted.Left) * 4, inside.Width * 4);
                    }
                    finally
                    {
                        whole.UnlockBits(data);
                    }
                }
                Opaque(into, intoWidth, new Rectangle(at, area.Size));
                return true;
            }
            catch (Exception)
            {
                return false; // e.g. the window closed
            }
        }

        /// <summary>All (nearly) one colour, as a failed window picture is. A game frame never is.</summary>
        private static bool IsBlank(BitmapData data, Rectangle part)
        {
            int min = 255 * 3, max = 0;
            long count = (long)part.Width * part.Height;
            // Every 97th pixel: a prime step, so it doesn't line up with rows.
            for (long i = 0; i < count; i += 97)
            {
                int x = part.Left + (int)(i % part.Width), y = part.Top + (int)(i / part.Width);
                IntPtr pixel = data.Scan0 + y * data.Stride + x * 4;
                int brightness = Marshal.ReadByte(pixel) + Marshal.ReadByte(pixel, 1) + Marshal.ReadByte(pixel, 2);
                if (brightness < min) min = brightness;
                if (brightness > max) max = brightness;
            }
            return max - min < 24;
        }

        /// <summary>A screen or window picture's alpha isn't meaningful: made opaque over the part written.</summary>
        private static void Opaque(byte[] pixels, int width, Rectangle part)
        {
            for (int row = part.Top; row < part.Bottom; row++)
            {
                int end = (row * width + part.Right) * 4;
                for (int i = (row * width + part.Left) * 4 + 3; i < end; i += 4) pixels[i] = 255;
            }
        }
    }
}
