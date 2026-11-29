using System;
using System.Runtime.InteropServices;
using Blish_HUD;
using Microsoft.Xna.Framework;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// The game's window: where its client area is on screen, and how much bigger the game draws its interface with its
    /// own DPI Scaling option on. Blish HUD's <c>GetDpiScaleRatio</c> isn't used for that: it follows Blish HUD's own DPI
    /// setting, which the player can set differently from the game's.
    /// </summary>
    internal static class Gw2Window
    {
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);

        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }

        private static float _dpiScale = 1;
        private static DateTime _dpiCheckedUtc;

        /// <summary>
        /// With the game's DPI Scaling option on, it draws its interface, map and compass bigger by the monitor's scale
        /// (Windows display scaling), but Mumble's map scale and compass size don't include it. 1 with the option off.
        /// Checked once a second, since the game window can move to another monitor.
        /// </summary>
        public static float GameDpiScale()
        {
            if (DateTime.UtcNow - _dpiCheckedUtc < TimeSpan.FromSeconds(1)) return _dpiScale;
            _dpiCheckedUtc = DateTime.UtcNow;
            float scale = 1;
            try
            {
                var window = GameService.GameIntegration.Gw2Instance.Gw2WindowHandle;
                if (GameService.GameIntegration.GfxSettings.DpiScaling == true && window != IntPtr.Zero)
                {
                    uint dpi = GetDpiForWindow(window);
                    if (dpi > 0) scale = dpi / 96f;
                }
            }
            catch (Exception) { } // GetDpiForWindow needs Windows 10 1607 or later
            return _dpiScale = scale;
        }

        /// <summary>The window's client area in screen pixels; false if there's no window or it has no size (minimised).</summary>
        public static bool TryGetClientArea(IntPtr window, out Rectangle area)
        {
            area = Rectangle.Empty;
            if (window == IntPtr.Zero || !GetClientRect(window, out var rect)) return false;
            var origin = new NativePoint();
            if (!ClientToScreen(window, ref origin)) return false;
            area = new Rectangle(origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
            return area.Width > 0 && area.Height > 0;
        }

        /// <summary>The game's client area in screen pixels, as <see cref="TryGetClientArea(IntPtr, out Rectangle)"/>.</summary>
        public static bool TryGetClientArea(out Rectangle area) =>
            TryGetClientArea(GameService.GameIntegration.Gw2Instance.Gw2WindowHandle, out area);
    }
}
