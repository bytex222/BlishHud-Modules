using Blish_HUD;
using Microsoft.Xna.Framework;

namespace Bytex.ModuleShared
{
    /// <summary>Where the game's minimap (compass) is, in Blish HUD's UI units.</summary>
    internal static class Minimap
    {
        // Between the bottom of the minimap and the bottom of the screen, in screen pixels.
        private const int BottomGap = 36;

        /// <summary>
        /// Screen pixels (as Mumble reports them) per UI unit. Mumble's map scale and compass size leave out the game's
        /// DPI scaling (<see cref="Gw2Window.GameDpiScale"/>).
        /// </summary>
        public static float PixelsPerUnit() => GameService.Graphics.UIScaleMultiplier / Gw2Window.GameDpiScale();

        /// <summary>
        /// The compass in UI units. Mumble gives its size in screen pixels before DPI scaling; it sits at the right edge,
        /// either at the top or just above the bottom.
        /// </summary>
        public static Rectangle Bounds()
        {
            var ui = GameService.Gw2Mumble.UI;
            var screen = GameService.Graphics.SpriteScreen;
            float scale = PixelsPerUnit();
            int width = (int)(ui.CompassSize.Width / scale);
            int height = (int)(ui.CompassSize.Height / scale);
            int y = ui.IsCompassTopRight ? 0 : screen.Height - height - (int)(BottomGap / scale);
            return new Rectangle(screen.Width - width, y, width, height);
        }
    }
}
