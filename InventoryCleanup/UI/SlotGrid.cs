using System;
using System.Collections.Generic;
using System.Linq;
using Blish_HUD;
using Blish_HUD.Content;
using Blish_HUD.Controls;
using Blish_HUD.Input;
using Bytex.InventoryCleanup.Advice;
using Bytex.InventoryCleanup.Data;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Bytex.InventoryCleanup.UI
{
    /// <summary>What a slot grid needs from the window.</summary>
    internal interface IGridHost
    {
        CleanupResult Result { get; }
        AsyncTexture2D IconOf(int itemId);
        /// <summary>Whether a slot's advice is among those shown (the others are dimmed).</summary>
        bool Shown(Slot slot);
        /// <summary>The right-click menu's entries for a slot.</summary>
        IEnumerable<ContextMenuStripItem> MenuFor(Slot slot);
        /// <summary>How advice is marked on the slots.</summary>
        Overlay.MarkerStyle MarkerStyle { get; }
        /// <summary>How big each slot is, in pixels (Item Icon Size).</summary>
        int IconSize { get; }
        /// <summary>Whether slots with this advice get a marker.</summary>
        bool ShowsMark(AdviceKind advice);
        /// <summary>The tooltip of a slot with an item.</summary>
        Tooltip TooltipFor(Slot slot);
    }

    /// <summary>
    /// Slots in sections, as the game's inventory shows them: each bag (or bank tab, or material category) under its
    /// heading, its slots in rows as wide as the control. Each item has its rarity frame, its count and its advice's
    /// marker in the chosen style. Drawn as one control, which sizes its height to fit.
    /// </summary>
    internal sealed class SlotGrid : Control
    {
        private const int Gap = 4;
        private const int HeaderHeight = 26;
        private const int SectionGap = 10;

        private readonly IGridHost _host;
        private readonly List<Section> _sections;
        private readonly ContextMenuStrip _menu;
        private readonly List<(Rectangle bounds, Slot slot)> _slots = new List<(Rectangle, Slot)>();
        // Each heading's place, section, title and count, worked out in the layout rather than every frame.
        private readonly List<(Rectangle bounds, Section section, string title, string count)> _headers = new List<(Rectangle, Section, string, string)>();
        private int _laidOutWidth = -1;
        // The slot size the layout was worked out for: Item Icon Size, which can change while the grid is shown.
        private int _laidOutSize = -1;
        private int SlotSize => Math.Max(16, _host.IconSize);
        private Slot _hovered;
        private Slot _menuSlot;

        /// <summary>A slot to draw a bright frame around (picked in the walkthrough); null for none.</summary>
        public Slot Highlight { get; set; }

        /// <summary>Show how full each section is at the right of its heading (off for the walkthrough's groups).</summary>
        public bool ShowSectionCounts { get; set; } = true;

        /// <summary>
        /// Each section under its heading; off, every section's slots in one run with no headings, as the game's inventory
        /// with bags hidden.
        /// </summary>
        public bool ShowHeadings
        {
            get => _showHeadings;
            set
            {
                if (_showHeadings == value) return;
                _showHeadings = value;
                _laidOutWidth = -1; // laid out again
                Layout();
            }
        }
        private bool _showHeadings = true;

        /// <summary>Raised when a slot with an item is clicked.</summary>
        public event Action<Slot> SlotClicked;

        public SlotGrid(IGridHost host, IEnumerable<Section> sections)
        {
            _host = host;
            _sections = sections.ToList();
            _menu = new ContextMenuStrip(() => _menuSlot == null ? Enumerable.Empty<ContextMenuStripItem>() : _host.MenuFor(_menuSlot));
        }

        /// <summary>Where a slot is drawn, in the control; empty if it isn't in it.</summary>
        public Rectangle BoundsOf(Slot slot)
        {
            Layout();
            foreach (var (bounds, s) in _slots)
                if (s == slot) return bounds;
            return Rectangle.Empty;
        }

        protected override void OnResized(ResizedEventArgs e)
        {
            base.OnResized(e);
            Layout();
        }

        private void Layout()
        {
            if (_laidOutWidth == Width && _laidOutSize == SlotSize) return;
            _laidOutWidth = Width;
            _laidOutSize = SlotSize;
            _slots.Clear();
            _headers.Clear();
            int columns = Math.Max(1, (Width + Gap) / (SlotSize + Gap));
            int y = 0;
            if (!ShowHeadings)
            {
                var all = _sections.SelectMany(s => s.Slots).ToList();
                for (int i = 0; i < all.Count; i++)
                    _slots.Add((new Rectangle(i % columns * (SlotSize + Gap), i / columns * (SlotSize + Gap), SlotSize, SlotSize), all[i]));
                Height = Math.Max(1, (all.Count + columns - 1) / columns * (SlotSize + Gap));
                return;
            }
            foreach (var section in _sections)
            {
                _headers.Add((new Rectangle(0, y, Width, HeaderHeight), section, TitleOf(section), CountOf(section)));
                y += HeaderHeight;
                for (int i = 0; i < section.Slots.Count; i++)
                {
                    int column = i % columns, row = i / columns;
                    _slots.Add((new Rectangle(column * (SlotSize + Gap), y + row * (SlotSize + Gap), SlotSize, SlotSize), section.Slots[i]));
                }
                int rows = (section.Slots.Count + columns - 1) / columns;
                y += rows * (SlotSize + Gap) + SectionGap;
            }
            Height = Math.Max(1, y);
        }

        private Slot SlotAt(Point point)
        {
            foreach (var (bounds, slot) in _slots)
                if (bounds.Contains(point)) return slot;
            return null;
        }

        protected override void OnMouseMoved(MouseEventArgs e)
        {
            base.OnMouseMoved(e);
            var slot = SlotAt(RelativeMousePosition);
            if (slot?.IsEmpty == true) slot = null;
            if (slot == _hovered) return;
            _hovered = slot;
            var old = Tooltip;
            Tooltip = slot == null || _host.Result == null ? null : _host.TooltipFor(slot);
            old?.Dispose();
        }

        protected override void OnMouseLeft(MouseEventArgs e)
        {
            base.OnMouseLeft(e);
            _hovered = null;
            var old = Tooltip;
            Tooltip = null;
            old?.Dispose();
        }

        protected override void OnClick(MouseEventArgs e)
        {
            base.OnClick(e);
            var slot = SlotAt(RelativeMousePosition);
            if (slot != null && !slot.IsEmpty) SlotClicked?.Invoke(slot);
        }

        protected override void OnRightMouseButtonReleased(MouseEventArgs e)
        {
            base.OnRightMouseButtonReleased(e);
            var slot = SlotAt(RelativeMousePosition);
            if (slot == null || slot.IsEmpty) return;
            _menuSlot = slot;
            _menu.Show(GameService.Input.Mouse.Position);
        }

        protected override void DisposeControl()
        {
            Tooltip?.Dispose();
            Tooltip = null;
            _menu.Dispose();
            base.DisposeControl();
        }

        /// <summary>A heading's title: the section's, with its bag's name after it.</summary>
        private string TitleOf(Section section)
        {
            var item = section.IconItemId > 0 ? _host.Result?.Item(section.IconItemId) : null;
            return item != null ? $"{section.Title}: {item.Name}" : section.Title;
        }

        /// <summary>"12 of 20 slots used"; for material storage, "37 of 52 stored".</summary>
        private static string CountOf(Section section) => section.Place.Kind == PlaceKind.Materials
            ? $"{section.Slots.Count(s => s.Count > 0)} of {section.Slots.Count} stored"
            : $"{section.Slots.Count(s => !s.IsEmpty)} of {section.Slots.Count} slots used";

        protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
        {
            Layout();
            var content = GameService.Content;
            var pixel = ContentService.Textures.Pixel;
            // Only what's scrolled into view (and a row either side) is drawn, so only those slots' icons are asked
            // for: material storage alone is 400-odd slots.
            var visible = VisibleArea();
            visible.Inflate(0, SlotSize + Gap);
            // The stack count follows the slot's size (14 at the default 42 px).
            int size = SlotSize;
            var countFont = size < 36 ? content.DefaultFont12 : size <= 52 ? content.DefaultFont14 : size <= 66 ? content.DefaultFont16 : content.DefaultFont18;

            foreach (var (rect, section, title, count) in _headers)
            {
                if (!rect.Intersects(visible)) continue;
                int left = 0;
                if (section.IconItemId > 0)
                {
                    spriteBatch.DrawOnCtrl(this, _host.IconOf(section.IconItemId), new Rectangle(0, rect.Y + 2, 20, 20));
                    left = 26;
                }
                spriteBatch.DrawStringOnCtrl(this, title, content.DefaultFont16, new Rectangle(left, rect.Y, rect.Width - left, rect.Height - 4),
                    ContentService.Colors.ColonialWhite, false, HorizontalAlignment.Left, VerticalAlignment.Middle);
                if (ShowSectionCounts) spriteBatch.DrawStringOnCtrl(this, count, content.DefaultFont12, new Rectangle(0, rect.Y, rect.Width - 4, rect.Height - 4),
                    Color.LightGray, false, HorizontalAlignment.Right, VerticalAlignment.Middle);
            }

            foreach (var (rect, slot) in _slots)
            {
                if (!rect.Intersects(visible)) continue;
                spriteBatch.DrawOnCtrl(this, pixel, rect, Color.Black * 0.55f);
                if (slot.IsEmpty)
                {
                    DrawFrame(spriteBatch, rect, Color.White * 0.12f, 1);
                    continue;
                }
                bool none = slot.Count == 0; // a material with nothing stored
                spriteBatch.DrawOnCtrl(this, _host.IconOf(slot.ItemId), rect, none ? Color.White * 0.25f : Color.White);
                var item = _host.Result?.Item(slot.ItemId);
                DrawFrame(spriteBatch, rect, Rarity.ColorOf(item?.Rarity) * 0.8f, 1);

                // Big stacks shortened as Item Search does ("12.3K"); the tooltip has the whole number.
                if (slot.Count > 1)
                    spriteBatch.DrawStringOnCtrl(this, ItemSearch.Short(slot.Count), countFont,
                        new Rectangle(rect.X, rect.Y + 1, rect.Width - 3, rect.Height), Color.White, false, true, 1,
                        HorizontalAlignment.Right, VerticalAlignment.Top);

                // Equipped items have no advice; they're marked as Currently Equipped.
                if (Advices.Marked(slot) && _host.ShowsMark(Advices.Of(slot)))
                {
                    var advice = Advices.Of(slot);
                    Overlay.Markers.Draw(_host.MarkerStyle, rect, Advices.ColorOf(advice), Advices.Glyph(advice),
                        (r, c) => spriteBatch.DrawOnCtrl(this, pixel, r, c),
                        (t, font, box, c) => spriteBatch.DrawStringOnCtrl(this, t, font, box, c, false, HorizontalAlignment.Center, VerticalAlignment.Middle));
                }
                if (!none && !_host.Shown(slot)) spriteBatch.DrawOnCtrl(this, pixel, rect, Color.Black * 0.7f);
                if (slot == _hovered) spriteBatch.DrawOnCtrl(this, pixel, rect, Color.White * 0.15f);
                if (slot == Highlight) DrawFrame(spriteBatch, new Rectangle(rect.X - 3, rect.Y - 3, rect.Width + 6, rect.Height + 6), Color.White, 2);
            }
        }

        /// <summary>The part of the control its scrolling panels and window show, in its own coordinates.</summary>
        private Rectangle VisibleArea()
        {
            var own = AbsoluteBounds;
            var visible = own;
            for (Container parent = Parent; parent != null; parent = parent.Parent)
            {
                var bounds = parent.AbsoluteBounds;
                var region = parent.ContentRegion;
                visible = Rectangle.Intersect(visible, new Rectangle(bounds.X + region.X, bounds.Y + region.Y, region.Width, region.Height));
            }
            return new Rectangle(visible.X - own.X, visible.Y - own.Y, visible.Width, visible.Height);
        }

        private void DrawFrame(SpriteBatch spriteBatch, Rectangle rect, Color color, int thickness)
        {
            var pixel = ContentService.Textures.Pixel;
            spriteBatch.DrawOnCtrl(this, pixel, new Rectangle(rect.X, rect.Y, rect.Width, thickness), color);
            spriteBatch.DrawOnCtrl(this, pixel, new Rectangle(rect.X, rect.Bottom - thickness, rect.Width, thickness), color);
            spriteBatch.DrawOnCtrl(this, pixel, new Rectangle(rect.X, rect.Y, thickness, rect.Height), color);
            spriteBatch.DrawOnCtrl(this, pixel, new Rectangle(rect.Right - thickness, rect.Y, thickness, rect.Height), color);
        }
    }
}
