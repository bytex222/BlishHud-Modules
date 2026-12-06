using System;
using Blish_HUD;
using Blish_HUD.Controls;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>
    /// The Refresh button in the game's inventory, left of the Display in Inventory toggle and as big as the Deposit All
    /// Materials button: reads the character's bags from the API again. Shown only while the window's overlay is on.
    /// </summary>
    internal sealed class RefreshButton : OverlayButton
    {
        // One turn every this many seconds while a load runs.
        private const float TurnSeconds = 1.2f;

        // The game's sync arrows (156329) in the Deposit All Materials button's colours: its parchment face and dark edge.
        private readonly Texture2D _arrows;
        private const string IdleText = "Read this character's bags from the GW2 API again. The API can be a few minutes behind.";

        private readonly Func<string> _busy;
        private float _angle;

        /// <param name="busy">While a load runs, what it's doing; null otherwise.</param>
        public RefreshButton(Texture2D arrows, Func<string> busy)
        {
            _arrows = arrows;
            _busy = busy;
            BasicTooltipText = IdleText;
        }

        public override void DoUpdate(GameTime gameTime)
        {
            base.DoUpdate(gameTime);
            string busy = _busy();
            // Anticlockwise, the way its arrows point (a positive angle turns clockwise on screen, y being down).
            if (busy != null) _angle = (_angle - (float)gameTime.ElapsedGameTime.TotalSeconds / TurnSeconds * MathHelper.TwoPi) % MathHelper.TwoPi;
            else _angle = 0;
            string text = busy == null ? IdleText : $"{busy} Refresh can be used again once it's done.";
            if (BasicTooltipText != text) BasicTooltipText = text;
        }

        protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
        {
            var texture = _arrows;
            var origin = new Vector2(texture.Width / 2f, texture.Height / 2f);
            var centre = new Rectangle(Width / 2, Height / 2, Width, Height); // placed by its centre
            spriteBatch.DrawOnCtrl(this, texture, centre, null, MouseOver ? Color.White : Color.White * 0.85f, _angle, origin);
        }
    }
}
