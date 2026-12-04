using System;
using Blish_HUD;
using Blish_HUD.Controls;
using Microsoft.Xna.Framework;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>
    /// A button in the game's inventory, beside its Deposit All Materials button: placed by <see cref="InventoryOverlay"/>
    /// in screen pixels each frame, shown only while the inventory and that button are found.
    /// </summary>
    internal abstract class OverlayButton : Control
    {
        protected OverlayButton()
        {
            Visible = false;
            // Under the markers' overlay (-10), so the advice line by the cursor is drawn over the buttons; the overlay
            // never takes the mouse, so they're still clicked. Markers are only over slots, never over the buttons.
            ZIndex = -11;
        }

        protected override CaptureType CapturesInput() => CaptureType.Mouse;

        /// <summary>Shows it over this square (screen pixels), or hides it if there's none.</summary>
        public void Place(System.Drawing.Rectangle? at)
        {
            if (at is System.Drawing.Rectangle r && r.Width > 0)
            {
                float scale = GameService.Graphics.UIScaleMultiplier;
                int size = Math.Max(1, (int)Math.Round(r.Width / scale));
                var location = new Point((int)Math.Round(r.X / scale), (int)Math.Round(r.Y / scale));
                if (Location != location) Location = location;
                if (Size.X != size || Size.Y != size) Size = new Point(size, size);
                if (!Visible) Show();
            }
            else if (Visible)
            {
                Hide();
            }
        }
    }
}
