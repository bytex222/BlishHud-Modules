using System;
using Blish_HUD;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>
    /// The game's bag, as big as the Deposit All Materials button and just left of it: turns Display in Inventory on
    /// or off. Shown whenever the inventory and that button are found (unless its setting hides it), greyed out while
    /// the display is off.
    /// </summary>
    internal sealed class DisplayToggleButton : OverlayButton
    {
        private const string OnText = "Display in Inventory is on. Click to turn it off.";
        private const string OffText = "Display in Inventory is off. Click to turn it on.";

        // The game's bag (asset 156670), bundled.
        private readonly Texture2D _bag;
        private readonly Func<bool> _on;

        public DisplayToggleButton(Texture2D bag, Func<bool> on)
        {
            _bag = bag;
            _on = on;
            BasicTooltipText = on() ? OnText : OffText;
        }

        public override void DoUpdate(GameTime gameTime)
        {
            base.DoUpdate(gameTime);
            string text = _on() ? OnText : OffText;
            if (BasicTooltipText != text) BasicTooltipText = text;
        }

        protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
        {
            var tint = _on()
                ? MouseOver ? Color.White : Color.White * 0.85f
                : MouseOver ? Color.LightGray * 0.85f : Color.Gray * 0.7f;
            spriteBatch.DrawOnCtrl(this, _bag, new Rectangle(0, 0, Width, Height), tint);
        }
    }
}
