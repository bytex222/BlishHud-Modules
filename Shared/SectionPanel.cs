using Blish_HUD;
using Blish_HUD.Controls;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// A settings section laid out as the game's Options window: its heading flush left, and everything in it (rows, the
    /// module's own controls, buttons) indented below it. It has no box of its own; a boxed section
    /// (<see cref="SettingsSection.Boxed"/>) is one of these inside Blish HUD's bordered panel. The heading is drawn by
    /// Blish HUD (DrawStringOnCtrl, in its font) in the space the panel's padding leaves above its contents.
    /// </summary>
    internal sealed class SectionPanel : FlowPanel
    {
        /// <summary>How far the contents are indented from the heading (16 px at the game's Normal UI size).</summary>
        public const int Indent = 18;
        /// <summary>
        /// From the bottom of the heading's line to the top of the first thing drawn below it (a checkbox, a box or
        /// dropdown, a button), the same in every section whatever its first row is.
        /// </summary>
        public const int HeadingGap = 6;

        private string _heading = "";
        private int _firstRowInset;

        /// <summary>The section's heading; none (and no room for one) if null.</summary>
        public string Heading
        {
            get => _heading;
            set
            {
                _heading = value ?? "";
                UpdatePadding();
            }
        }

        /// <summary>
        /// How far below its own top the first row draws anything (a row is taller than its checkbox or box), so the
        /// gap under the heading can be measured to what's seen rather than to the row's edge.
        /// </summary>
        public int FirstRowInset
        {
            get => _firstRowInset;
            set
            {
                _firstRowInset = value;
                UpdatePadding();
            }
        }

        /// <summary>The heading's line: the height of its font's line, so the text never runs into the rows.</summary>
        internal static int HeadingLine => GameService.Content.DefaultFont18.LineHeight;

        public SectionPanel()
        {
            FlowDirection = ControlFlowDirection.SingleTopToBottom;
            HeightSizingMode = SizingMode.AutoSize;
            OuterControlPadding = new Vector2(Indent, 0);
        }

        private void UpdatePadding()
        {
            int top = _heading.Length > 0 ? HeadingLine + HeadingGap - _firstRowInset : 0;
            OuterControlPadding = new Vector2(Indent, top);
        }

        public override void PaintBeforeChildren(SpriteBatch spriteBatch, Rectangle bounds)
        {
            base.PaintBeforeChildren(spriteBatch, bounds);
            if (_heading.Length == 0) return;
            spriteBatch.DrawStringOnCtrl(this, _heading, GameService.Content.DefaultFont18, new Rectangle(0, 0, Width, HeadingLine),
                Color.White, false, HorizontalAlignment.Left, VerticalAlignment.Top);
        }
    }
}
