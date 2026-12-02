using System;
using Blish_HUD;
using Blish_HUD.Controls;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>
    /// The Refresh button in the game's inventory, left of its Deposit All Materials button and the same size: reads the
    /// character's bags from the API again. Placed by <see cref="InventoryOverlay"/> in screen pixels, shown only while
    /// the inventory is tracked and the deposit button was found.
    /// </summary>
    internal sealed class RefreshButton : Control
    {
        // The gap to the deposit button, as a share of the button's size.
        private const float Gap = 0.25f;
        // One turn every this many seconds while a load runs.
        private const float TurnSeconds = 1.2f;

        // The game's sync arrows (156329) in the Deposit All Materials button's colours: its parchment face and dark edge.
        private readonly Texture2D _arrows;
        private readonly Func<bool> _loading;
        private float _angle;

        public RefreshButton(Texture2D arrows, Func<bool> loading)
        {
            _arrows = arrows;
            _loading = loading;
            Visible = false;
            ZIndex = -9; // over the markers, under Blish HUD's windows
            BasicTooltipText = "Read this character's bags from the GW2 API again. The API can be a few minutes behind.";
        }

        protected override CaptureType CapturesInput() => CaptureType.Mouse;

        /// <summary>Shows it left of the deposit button (screen pixels), or hides it if there's none.</summary>
        public void Place(System.Drawing.Rectangle? deposit)
        {
            if (deposit is System.Drawing.Rectangle d && d.Width > 0)
            {
                float scale = GameService.Graphics.UIScaleMultiplier;
                int size = Math.Max(1, (int)Math.Round(d.Width / scale));
                int right = (int)Math.Round((d.X - d.Width * Gap) / scale);
                var location = new Point(right - size, (int)Math.Round(d.Y / scale));
                if (Location != location) Location = location;
                if (Size.X != size || Size.Y != size) Size = new Point(size, size);
                if (!Visible) Show();
            }
            else if (Visible)
            {
                Hide();
            }
        }

        public override void DoUpdate(GameTime gameTime)
        {
            base.DoUpdate(gameTime);
            // Anticlockwise, the way its arrows point (a positive angle turns clockwise on screen, y being down).
            if (_loading()) _angle = (_angle - (float)gameTime.ElapsedGameTime.TotalSeconds / TurnSeconds * MathHelper.TwoPi) % MathHelper.TwoPi;
            else _angle = 0;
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
