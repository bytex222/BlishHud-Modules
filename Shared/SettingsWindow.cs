using System;
using System.Collections.Generic;
using Blish_HUD;
using Blish_HUD.Content;
using Blish_HUD.Controls;
using Blish_HUD.Graphics.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// The module's settings window: Blish HUD's tabbed window, as Mounts &amp; More's, with the tabs' icons down the left
    /// in the order they're added. Every module adds Information and Help (<see cref="ModuleInfoView"/>) and
    /// Updates (<see cref="ModuleUpdatesView"/>) last.
    /// Each opening builds the shown tab's view afresh, as <see cref="StandardWindow.Show(IView)"/> did.
    /// </summary>
    internal sealed class SettingsWindow : TabbedWindow2
    {
        /// <summary>GW2 icons (32 px, the game's menu style) for the tabs.</summary>
        public static class Icons
        {
            public const int General = 155052;   // cog
            public const int Info = 440023;      // "i" in a circle
            public const int Updates = 156764;   // box with an arrow up
            public const int Chat = 1234950;     // speech bubble
            public const int Mouse = 156734;
            public const int Grid = 440021;      // a grid of dots: bars, icons
            public const int Layouts = 156720;   // stacked plates
            public const int Bag = 156670;
            public const int Inventory = 157098; // the game's Inventory menu icon, a backpack
            public const int Clock = 496252;
            public const int Hourglass = 156599;
            public const int List = 156909;
            public const int Eye = 605021;
            public const int Key = 155048;
            public const int Wrench = 156736;
            public const int Chest = 1078535;
        }

        /// <summary>The window's size; it can't be resized.</summary>
        public static readonly Point DefaultSize = new Point(760, 700);

        private int _nextPriority = 1;

        /// <param name="id">Where Blish HUD saves the window's position; each module keeps its old one.</param>
        public SettingsWindow(string title, Texture2D emblem, string id)
            // Event Table's window: Blish HUD's own background (1024 × 780, in its files, so it's loaded at once;
            // WindowBase2 reads the texture's size when it's built, which a texture still downloading gets wrong),
            // the content right of the 46 px sidebar from below the title bar to the bottom.
            // Its 930 × 750 is scaled down to 760 × 700 (the background stretches to fit), wide enough for a settings
            // page's names, controls and Default buttons.
            : base(GameService.Content.GetTexture("controls/window/502049"), new Rectangle(35, 26, 930, 710), new Rectangle(81, 11, 884, 710), DefaultSize)
        {
            // A fixed size (not resizable), so only the position is saved.
            Parent = GameService.Graphics.SpriteScreen;
            Title = title;
            Emblem = emblem;
            Id = id;
            SavesPosition = true;
        }

        /// <summary>Adds a tab below those added before it. <paramref name="view"/> builds a new view each time it's shown.</summary>
        public Tab AddTab(string name, int iconAssetId, Func<IView> view) =>
            AddTab(name, AsyncTexture2D.FromAssetId(iconAssetId), view);

        /// <summary>
        /// Adds a tab with an icon of the module's own (a 32 px texture from its ref folder, e.g. a game icon recoloured to
        /// the menu icons' parchment), which the module disposes on unload.
        /// </summary>
        public Tab AddTab(string name, AsyncTexture2D icon, Func<IView> view)
        {
            // TabCollection sorts by OrderPriority from the lowest, and turns 0 into the tab count, so each gets its own.
            var tab = new Tab(icon, view, name, _nextPriority++);
            Tabs.Add(tab);
            return tab;
        }

        protected override void OnTabChanged(ValueChangedEventArgs<Tab> e)
        {
            Subtitle = e.NewValue?.Name;
            // While hidden the view is built by Open, so the first tab added isn't built at load, nor twice on opening.
            if (!Visible) return;
            CloseView();
            base.OnTabChanged(e);
        }

        protected override void OnHidden(EventArgs e)
        {
            CloseView();
            base.OnHidden(e);
        }

        /// <summary>
        /// Unloads the shown view and disposes its controls. WindowBase2 only takes them off the window, which would
        /// leave lists in them (Blish Icon Manager's icons, Instant Inventory Items's layouts) following the module's events.
        /// </summary>
        private void CloseView()
        {
            var old = new List<Control>();
            foreach (var child in Children) old.Add(child);
            ClearView();
            CurrentView = null; // already unloaded, so ShowView doesn't unload it again
            foreach (var control in old) control.Dispose();
        }

        /// <summary>Shows the window at <paramref name="tab"/>, or at the tab last shown.</summary>
        public void Open(Tab tab = null)
        {
            if (!Visible)
            {
                if (tab != null) SelectedTab = tab;
                if (SelectedTab != null) ShowView(SelectedTab.View());
                Show();
            }
            else if (tab != null)
            {
                SelectedTab = tab;
            }
            BringWindowToFront();
        }

        /// <summary>Hides the window if it's showing, else opens it.</summary>
        public void Toggle()
        {
            if (Visible) Hide();
            else Open();
        }
    }
}
