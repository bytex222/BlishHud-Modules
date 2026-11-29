using Blish_HUD;
using Blish_HUD.Controls;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// A settings section laid out as the game's Options window: its heading flush left, with no box, and everything in
    /// it (rows, the module's own controls, buttons) indented below it. The heading is drawn by Blish HUD
    /// (DrawStringOnCtrl, in its font) in the space the panel's padding leaves above its contents.
    /// </summary>
    internal sealed class SectionPanel : FlowPanel
    {
        /// <summary>How far the contents are indented from the heading (16 px at the game's Normal UI size).</summary>
        public const int Indent = 18;
        /// <summary>The heading's height above the contents (17 px at Normal UI).</summary>
        public const int HeadingHeight = 19;

        private string _heading = "";

        /// <summary>The section's heading; none (and no room for one) if null.</summary>
        public string Heading
        {
            get => _heading;
            set
            {
                _heading = value ?? "";
                OuterControlPadding = new Vector2(Indent, _heading.Length > 0 ? HeadingHeight : 0);
            }
        }

        public SectionPanel()
        {
            FlowDirection = ControlFlowDirection.SingleTopToBottom;
            HeightSizingMode = SizingMode.AutoSize;
            OuterControlPadding = new Vector2(Indent, 0);
        }

        public override void PaintBeforeChildren(SpriteBatch spriteBatch, Rectangle bounds)
        {
            base.PaintBeforeChildren(spriteBatch, bounds);
            if (_heading.Length == 0) return;
            spriteBatch.DrawStringOnCtrl(this, _heading, GameService.Content.DefaultFont18, new Rectangle(0, 0, Width, HeadingHeight),
                Color.White, false, HorizontalAlignment.Left, VerticalAlignment.Middle);
        }
    }
}
