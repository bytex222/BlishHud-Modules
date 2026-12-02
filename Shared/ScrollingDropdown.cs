using System;
using Blish_HUD;
using Blish_HUD.Controls;
using Blish_HUD.Input;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// Blish HUD's dropdown, whose list scrolls: Blish HUD 1.3.0's shows every entry at once, running off the screen
    /// when there are many. The box is Blish HUD's own (its <see cref="Dropdown.Items"/>, <see cref="Dropdown.SelectedItem"/>
    /// and <see cref="Dropdown.ValueChanged"/> too); the list opened from it shows at most <see cref="MaxShown"/> entries
    /// (fewer if the screen has no room for them), drawn as Blish HUD draws its own, and scrolls with the mouse wheel or
    /// the bar at its right.
    /// </summary>
    internal class ScrollingDropdown : Dropdown
    {
        /// <summary>The most entries the open list shows at once.</summary>
        public int MaxShown { get; set; } = 12;

        private ListPanel _panel;
        // The list was just closed by pressing on the box: that press's click mustn't open it again (as Blish HUD's).
        private bool _hadPanel;

        protected override void OnClick(MouseEventArgs e)
        {
            // Not Blish HUD's (base), which would open its own list (even greyed out).
            if (!Enabled) return;
            if (_panel == null && !_hadPanel) _panel = new ListPanel(this);
            else _hadPanel = false;
        }

        /// <summary>Closes the list if it's open.</summary>
        public void HideList()
        {
            _hadPanel = MouseOver;
            _panel?.Dispose();
        }

        private void HideListWithoutDebounce()
        {
            HideList();
            _hadPanel = false;
        }

        protected override void DisposeControl()
        {
            _panel?.Dispose();
            _panel = null;
            base.DisposeControl();
        }

        /// <summary>The open list: on the screen, over everything, below the box (or above it, if there's more room there).</summary>
        private sealed class ListPanel : Control
        {
            private const int TooltipDelayMs = 800;
            private const int MovedCloseDistance = 20; // the box scrolled away, as Blish HUD's closes
            private const int WheelRows = 3;
            private const int ArrowRoom = 16;          // the box's arrow column, where the bar goes
            private const int BarWidth = 8;

            private static readonly Color TextColor = Color.FromNonPremultiplied(239, 240, 239, 255);
            private static readonly Color HighlightColor = new Color(45, 37, 25, 255);
            private static readonly Color TrackColor = new Color(30, 27, 22, 255);
            private static readonly Color ThumbColor = new Color(150, 140, 110, 255);
            private static readonly Color ThumbLitColor = new Color(205, 195, 160, 255);

            private ScrollingDropdown _owner;
            private readonly int _rows;
            private readonly int _startY;
            private int _first;
            private int _highlighted = -1;
            private double _hoverMs;
            // Dragging the bar's thumb: where on the thumb it was taken, in pixels from its top.
            private int? _dragOffset;
            private bool _pressOnBar;

            public ListPanel(ScrollingDropdown owner)
            {
                _owner = owner;
                int rowHeight = RowHeight;
                var box = owner.AbsoluteBounds;
                var screen = GameService.Graphics.SpriteScreen;
                int below = screen.Bottom - box.Bottom, above = box.Top - screen.Top;
                int count = owner.Items.Count;
                int fit = Math.Max(1, Math.Max(below, above) / rowHeight);
                _rows = Math.Max(1, Math.Min(count, Math.Min(owner.MaxShown, fit)));
                Size = new Point(owner.Width, _rows * rowHeight);
                Location = PanelLocation();
                _startY = Location.Y;
                ZIndex = Screen.TOOLTIP_BASEZINDEX;

                // The chosen entry in view, a few rows down if it can be.
                int chosen = owner.Items.IndexOf(owner.SelectedItem);
                if (chosen >= 0) FirstShown = chosen - _rows / 3;

                Parent = screen;
                GameService.Input.Mouse.LeftMouseButtonPressed += Mouse_PressedOff;
                GameService.Input.Mouse.RightMouseButtonPressed += Mouse_PressedOff;
            }

            private int RowHeight => Math.Max(1, _owner.Height);
            private int Count => _owner?.Items.Count ?? 0;
            private bool Scrolls => Count > _rows;
            private int MaxFirst => Math.Max(0, Count - _rows);

            private int FirstShown
            {
                get => _first;
                set => _first = Math.Max(0, Math.Min(MaxFirst, value));
            }

            protected override CaptureType CapturesInput() => CaptureType.Mouse | CaptureType.MouseWheel;

            private Point PanelLocation()
            {
                var box = _owner.AbsoluteBounds;
                var screen = GameService.Graphics.SpriteScreen;
                int below = screen.Bottom - box.Bottom - Height, above = box.Top - screen.Top - Height;
                return below > 0 || below > above
                    ? new Point(box.X, box.Bottom - 1)
                    : new Point(box.X, box.Top - Height - 1);
            }

            // ---- The bar ----

            private Rectangle Track => new Rectangle(Width - 5 - ArrowRoom + (ArrowRoom - BarWidth) / 2, 2, BarWidth, Height - 4);

            private Rectangle Thumb
            {
                get
                {
                    var track = Track;
                    int height = Math.Max(12, track.Height * _rows / Math.Max(1, Count));
                    int y = MaxFirst == 0 ? track.Y : track.Y + (track.Height - height) * FirstShown / MaxFirst;
                    return new Rectangle(track.X, y, track.Width, height);
                }
            }

            private bool OnBar(Point p) => Scrolls && p.X >= Width - 5 - ArrowRoom;

            /// <summary>Moves the list so the thumb's top is at <paramref name="y"/> (the panel's pixels).</summary>
            private void DragThumbTo(int y)
            {
                var track = Track;
                int room = track.Height - Thumb.Height;
                if (room <= 0) return;
                FirstShown = (int)Math.Round((y - track.Y) * MaxFirst / (double)room);
            }

            // ---- Input ----

            private void Mouse_PressedOff(object sender, MouseEventArgs e)
            {
                if (MouseOver || _owner == null) return;
                // A right press closing it mustn't eat the next left click (as Blish HUD's).
                if (e.EventType == MouseEventType.RightMouseButtonPressed) _owner.HideListWithoutDebounce();
                else _owner.HideList();
            }

            protected override void OnMouseMoved(MouseEventArgs e)
            {
                var p = RelativeMousePosition;
                int highlighted = _dragOffset != null || OnBar(p) ? -1 : FirstShown + p.Y / RowHeight;
                if (highlighted != _highlighted) _hoverMs = 0;
                _highlighted = highlighted;
                base.OnMouseMoved(e);
            }

            protected override void OnMouseLeft(MouseEventArgs e)
            {
                _highlighted = -1;
                base.OnMouseLeft(e);
            }

            protected override void OnLeftMouseButtonPressed(MouseEventArgs e)
            {
                var p = RelativeMousePosition;
                _pressOnBar = OnBar(p);
                if (_pressOnBar)
                {
                    var thumb = Thumb;
                    // On the thumb: drag it from where it was taken. On the track: the thumb jumps there, centred, and drags.
                    if (thumb.Contains(p)) _dragOffset = p.Y - thumb.Y;
                    else
                    {
                        _dragOffset = thumb.Height / 2;
                        DragThumbTo(p.Y - _dragOffset.Value);
                    }
                }
                base.OnLeftMouseButtonPressed(e);
            }

            protected override void OnMouseWheelScrolled(MouseEventArgs e)
            {
                // As Blish HUD's scrollbar reads the wheel: its sign, one event per notch.
                int sign = Math.Sign(GameService.Input.Mouse.State.ScrollWheelValue);
                if (sign != 0)
                {
                    FirstShown -= sign * WheelRows;
                    var p = RelativeMousePosition;
                    if (!OnBar(p)) _highlighted = FirstShown + p.Y / RowHeight;
                }
                base.OnMouseWheelScrolled(e);
            }

            protected override void OnClick(MouseEventArgs e)
            {
                if (_pressOnBar || _owner == null) return;
                int index = FirstShown + RelativeMousePosition.Y / RowHeight;
                if (index < 0 || index >= Count) return;
                var owner = _owner;
                owner.SelectedItem = owner.Items[index];
                base.OnClick(e);
                Dispose();
            }

            public override void DoUpdate(GameTime gameTime)
            {
                if (_owner == null) return;
                // Gone with its box: hidden (its window closed, say), taken off the screen, or scrolled away.
                if (!ShownOnScreen(_owner))
                {
                    Dispose();
                    return;
                }
                Location = PanelLocation();
                if (Math.Abs(Location.Y - _startY) > MovedCloseDistance)
                {
                    Dispose();
                    return;
                }

                FirstShown = FirstShown; // the entries may have changed while it's open
                if (_dragOffset != null)
                {
                    if (GameService.Input.Mouse.State.LeftButton == Microsoft.Xna.Framework.Input.ButtonState.Pressed)
                        DragThumbTo(RelativeMousePosition.Y - _dragOffset.Value);
                    else _dragOffset = null;
                }

                // The whole entry as a tooltip after a moment on it, for one cut off.
                _hoverMs = MouseOver && _highlighted >= 0 ? _hoverMs + gameTime.ElapsedGameTime.TotalMilliseconds : 0;
                string tooltip = _hoverMs > TooltipDelayMs && _highlighted < Count ? _owner.Items[_highlighted] : string.Empty;
                if (BasicTooltipText != tooltip) BasicTooltipText = tooltip;
            }

            private static bool ShownOnScreen(Control control)
            {
                var screen = GameService.Graphics.SpriteScreen;
                for (var c = control; c != null; c = c.Parent)
                {
                    if (!c.Visible) return false;
                    if (c == screen) return true;
                }
                return false;
            }

            protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
            {
                if (_owner == null) return;
                var pixel = ContentService.Textures.Pixel;
                int rowHeight = RowHeight;
                spriteBatch.DrawOnCtrl(this, pixel, new Rectangle(Point.Zero, Size), Color.Black);

                var font = GameService.Content.DefaultFont14;
                for (int row = 0; row < _rows && FirstShown + row < Count; row++)
                {
                    int index = FirstShown + row;
                    bool lit = index == _highlighted;
                    if (lit) spriteBatch.DrawOnCtrl(this, pixel, new Rectangle(2, 2 + rowHeight * row, Width - 12 - ArrowRoom, rowHeight - 4), HighlightColor);
                    spriteBatch.DrawStringOnCtrl(this, _owner.Items[index], font,
                        new Rectangle(8, rowHeight * row, Width - 13 - ArrowRoom, rowHeight),
                        lit ? ContentService.Colors.Chardonnay : TextColor);
                }

                if (!Scrolls) return;
                spriteBatch.DrawOnCtrl(this, pixel, Track, TrackColor);
                bool thumbLit = _dragOffset != null || (MouseOver && Thumb.Contains(RelativeMousePosition));
                spriteBatch.DrawOnCtrl(this, pixel, Thumb, thumbLit ? ThumbLitColor : ThumbColor);
            }

            protected override void DisposeControl()
            {
                GameService.Input.Mouse.LeftMouseButtonPressed -= Mouse_PressedOff;
                GameService.Input.Mouse.RightMouseButtonPressed -= Mouse_PressedOff;
                if (_owner != null)
                {
                    if (_owner._panel == this) _owner._panel = null;
                    _owner = null;
                }
                base.DisposeControl();
            }
        }
    }
}
