using System;
using Blish_HUD;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>
    /// The module's icon in the colours of the game's bag, as big as the Deposit All Materials button and just left of it (or of the vault's or vendor's
    /// close button): turns the markers of the overlays its window shows on or off (the inventory's, the bank's or the
    /// material storage's, the vendor's). Shown whenever the window and that button are found (unless its setting
    /// hides it), greyed out while they're off. Right-clicking it opens the Inventory Cleanup window (the module's handler).
    /// </summary>
    internal sealed class DisplayToggleButton : OverlayButton
    {
        // InventoryCleanupButton-32.png, owned by the module.
        private readonly Texture2D _icon;
        private readonly Func<Overlays> _overlays;
        private readonly Func<bool> _on;

        /// <param name="overlays">The overlays the button's window shows now.</param>
        /// <param name="on">Whether any of them is on.</param>
        public DisplayToggleButton(Texture2D icon, Func<Overlays> overlays, Func<bool> on)
        {
            _icon = icon;
            _overlays = overlays;
            _on = on;
            BasicTooltipText = Text();
        }

        private string Text()
        {
            string names = OverlayNames.List(_overlays());
            names = names.Length == 0 ? "The markers" : names + " markers";
            return (_on() ? $"{names} are on. Click to turn them off." : $"{names} are off. Click to turn them on.")
                   + "\nRight-click to open the Inventory Cleanup window.";
        }

        public override void DoUpdate(GameTime gameTime)
        {
            base.DoUpdate(gameTime);
            string text = Text();
            if (BasicTooltipText != text) BasicTooltipText = text;
        }

        protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
        {
            var tint = _on()
                ? MouseOver ? Color.White : Color.White * 0.85f
                : MouseOver ? Color.LightGray * 0.85f : Color.Gray * 0.7f;
            spriteBatch.DrawOnCtrl(this, _icon, new Rectangle(0, 0, Width, Height), tint);
        }
    }
}
