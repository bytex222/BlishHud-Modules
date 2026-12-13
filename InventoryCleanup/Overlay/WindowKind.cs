using System;
using System.Collections.Generic;
using System.Drawing;
using Bytex.ModuleShared;

namespace Bytex.InventoryCleanup.Overlay
{
    /// <summary>The game's windows with item slots that Display in Inventory marks.</summary>
    internal enum WindowKind
    {
        /// <summary>The Inventory window (its bag emblem), one grid: the character's bags.</summary>
        Inventory,
        /// <summary>The Account Vault (at a bank NPC; its key and shield emblem): the character's bags on the left, the
        /// bank or the material storage on the right.</summary>
        AccountVault,
        /// <summary>A crafting station (its hammer and anvil emblem, the same at every station), laid out as the vault on
        /// its bank and material storage tabs.</summary>
        Workstation,
        /// <summary>A vendor's window, found by its Sell tab (the coins at its left), chosen or not, as it opens on the
        /// vendor's goods and the Sell tab is clicked. Only while it's chosen is there a list to mark: the character's
        /// items that can be sold, bag by bag.</summary>
        Vendor,
        /// <summary>The Hero window (its sword and shield emblem, the same on every tab). Only on its Equipment tab is
        /// there a grid to mark: the gear in the character's bags, packed four to a row with no bags or empty slots.</summary>
        Hero,
    }

    /// <summary>Which windows a scan looks for.</summary>
    [Flags]
    internal enum WindowKinds
    {
        None = 0,
        Inventory = 1 << WindowKind.Inventory,
        AccountVault = 1 << WindowKind.AccountVault,
        Workstation = 1 << WindowKind.Workstation,
        Vendor = 1 << WindowKind.Vendor,
        Hero = 1 << WindowKind.Hero,
        /// <summary>The windows the Interact Key opens.</summary>
        Interact = AccountVault | Workstation | Vendor,
        All = Inventory | AccountVault | Workstation | Vendor | Hero,
    }

    /// <summary>
    /// The overlays Display in Inventory is made of, each with its own setting to allow it and its own on and off
    /// toggle. The Account Vault's and crafting stations' grids are the Bank or the Material Storage overlay, by the tab
    /// the right grid shows (the left grid, the character's bags, goes with it).
    /// </summary>
    [Flags]
    internal enum Overlays
    {
        None = 0,
        Inventory = 1,
        Bank = 2,
        MaterialStorage = 4,
        Vendor = 8,
        /// <summary>The Hero window's Equipment tab.</summary>
        Hero = 16,
        /// <summary>The vault's or a station's grids before their tab is known.</summary>
        Vault = Bank | MaterialStorage,
        All = Inventory | Bank | MaterialStorage | Vendor | Hero,
    }

    internal static class OverlayNames
    {
        /// <summary>Every single overlay, in the order the settings list them.</summary>
        public static readonly Overlays[] Each = { Overlays.Inventory, Overlays.Bank, Overlays.MaterialStorage, Overlays.Vendor, Overlays.Hero };

        /// <summary>How the player sees an overlay's name.</summary>
        public static string Name(Overlays overlay)
        {
            switch (overlay)
            {
                case Overlays.Inventory: return "Inventory";
                case Overlays.Bank: return "Bank";
                case Overlays.MaterialStorage: return "Material Storage";
                case Overlays.Vendor: return "Vendor";
                case Overlays.Hero: return "Hero Equipment";
                default: return overlay.ToString();
            }
        }

        /// <summary>The overlays named in a list: "Bank", "Bank and Material Storage", "Inventory, Bank and Vendor".</summary>
        public static string List(Overlays overlays)
        {
            var names = new List<string>();
            foreach (var o in Each)
                if ((overlays & o) != 0) names.Add(Name(o));
            if (names.Count == 0) return "";
            if (names.Count == 1) return names[0];
            return string.Join(", ", names.GetRange(0, names.Count - 1)) + " and " + names[names.Count - 1];
        }

        /// <summary>The overlays a kind of window may show.</summary>
        public static Overlays Of(WindowKind kind) => kind == WindowKind.Inventory ? Overlays.Inventory
            : kind == WindowKind.Vendor ? Overlays.Vendor : kind == WindowKind.Hero ? Overlays.Hero : Overlays.Vault;

        /// <summary>The windows that show any of these overlays.</summary>
        public static WindowKinds Windows(Overlays overlays)
        {
            var kinds = WindowKinds.None;
            if ((overlays & Overlays.Inventory) != 0) kinds |= WindowKinds.Inventory;
            if ((overlays & Overlays.Vault) != 0) kinds |= WindowKinds.AccountVault | WindowKinds.Workstation;
            if ((overlays & Overlays.Vendor) != 0) kinds |= WindowKinds.Vendor;
            if ((overlays & Overlays.Hero) != 0) kinds |= WindowKinds.Hero;
            return kinds;
        }
    }

    /// <summary>What a pane's grid shows.</summary>
    internal enum PaneKind
    {
        /// <summary>The character's bags.</summary>
        Character,
        /// <summary>The bank or the material storage, whichever of the vault's tabs is chosen.</summary>
        Vault,
        /// <summary>The Hero window's Equipment tab: the gear in the character's bags (and shared slots), filtered and
        /// packed by the game, so each slot is identified by its icon rather than predicted from the bags' layout.</summary>
        Equipment,
    }

    /// <summary>What the overlay's buttons go by in a window.</summary>
    internal enum ButtonAnchor
    {
        /// <summary>Left of the inventory's Deposit All Materials button.</summary>
        Deposit,
        /// <summary>In the title bar left of the close button, found by the cog at the end of the right pane's search box.</summary>
        Cog,
        /// <summary>Left of the close button, found itself.</summary>
        Close,
        /// <summary>Left of the close button, at its fixed place from the emblem (a window that can't be resized).</summary>
        FixedClose,
    }

    /// <summary>
    /// A list of items rather than a grid (the vendor's Sell tab): each row a dark band as wide as the list with the
    /// item's icon at its left, under each bag's name. Measured in icon sizes (<see cref="WindowSpot.Icon"/>) from the
    /// emblem's centre.
    /// </summary>
    internal sealed class ListSpec
    {
        /// <summary>The rows' left edge, from the emblem's centre.</summary>
        public double Left;
        /// <summary>A row's height, its icon's size, and the icon's inset from the row's top left.</summary>
        public double RowHeight, IconSize, IconInset;
        /// <summary>The close button: its centre from the emblem's when the emblem is the first tab, and how much further
        /// up it is for each tab above the emblem's (the vendor's pages of goods, as many as it has).</summary>
        public double CloseRight, CloseUp, TabPitch;
        public int MaxTabsAbove;
        /// <summary>The close button's picture's share of an icon.</summary>
        public double CloseSize;
    }

    /// <summary>One grid of slots in a window, placed from the window's emblem.</summary>
    internal sealed class PaneSpec
    {
        public PaneKind Kind;
        /// <summary>The first slot's centre from the emblem's centre, in icon sizes (<see cref="WindowSpot.Icon"/>).</summary>
        public double FirstRight, FirstDown;
        /// <summary>How far either side of its place the first slot is looked for, in icon sizes; 0: 4 px, as the inventory's.</summary>
        public double Slack;
        /// <summary>The distance from one slot to the next, in icon sizes, where it's known; 0: worked out from the frames.</summary>
        public double Pitch;
        /// <summary>Nothing of the grid is read right of this, in icon sizes from the emblem's centre; 0: up to the next
        /// pane, or the picture's edge.</summary>
        public double Right;
    }

    /// <summary>A kind of window: how to find it, and where its grids are.</summary>
    internal sealed class WindowSpec
    {
        public WindowKind Kind;
        public WindowKinds Flag => (WindowKinds)(1 << (int)Kind);
        /// <summary>The overlays the window may show.</summary>
        public Overlays Overlays => OverlayNames.Of(Kind);
        /// <summary>For the log and the screenshots.</summary>
        public string Name;
        /// <summary>The emblem at the window's top left, cropped from the game's own 128 px texture (assets: inventory 156022, vault 156013, stations 156016, Hero 156020); the vendor's is its Sell tab's coins.</summary>
        public BgraImage Emblem;
        /// <summary>The emblem picture's size as drawn, in icon sizes.</summary>
        public double EmblemPerIcon;
        /// <summary>
        /// The emblem's size in the search's coarse pass (0: <see cref="IconFinder"/>'s own, 14 px). The vendor's coins,
        /// only they opaque, shrunk to 14 px look like a dozen other spots (skill icons, the inventory's own coins) and the
        /// Sell tab wasn't among the spots checked.
        /// </summary>
        public int CoarseSize;
        /// <summary>
        /// For a window whose emblem (<see cref="Emblem"/>) isn't the one at its top left: that one, looked for first, as
        /// it's bigger and surer to be found; null for none. The vendor's sack of goods, the Sell tab below it.
        /// </summary>
        public BgraImage Title;
        /// <summary>The title emblem's size as drawn; and the emblem's centre from the title's when it's the first tab, in
        /// icon sizes (a <see cref="ListSpec.TabPitch"/> further down for each tab above it).</summary>
        public double TitlePerIcon, TitleRight, TitleDown;
        /// <summary>The grids, the left one first; a second one is right of the first, which is read only up to it.</summary>
        public PaneSpec[] Panes = new PaneSpec[0];
        /// <summary>The window's list, for a window with a list rather than grids; null for the others.</summary>
        public ListSpec List;
        /// <summary>What the overlay's buttons go by.</summary>
        public ButtonAnchor Buttons;
        /// <summary>A check the emblem's place must also pass, besides looking like it; null for none.</summary>
        public Func<BgraImage, WindowSpot, bool> Check;
        /// <summary>For a window with a list: whether the list is shown now (the vendor's Sell tab chosen).</summary>
        public Func<BgraImage, WindowSpot, bool> ListShown;
        /// <summary>For a window whose grids are on one of its tabs: whether that tab is chosen now; null: always.</summary>
        public Func<BgraImage, WindowSpot, bool> PanesShown;
        /// <summary>Its slots may have a mark over their frame's top left corner (see <see cref="SlotReader.Picture"/>).</summary>
        public bool CornerMarks;
        /// <summary>For <see cref="ButtonAnchor.FixedClose"/>: the close button's centre from the emblem's, in icon sizes.</summary>
        public double CloseRight, CloseDown;
        /// <summary>
        /// The close button is followed from the Deposit All Materials button, at a fixed place from it (both are at the
        /// window's right edge, so they move together as it's made wider): the inventory's, which the overlay's buttons
        /// don't go by, followed only so clicking it closes the window.
        /// </summary>
        public bool CloseByDeposit;

        // Measured at 1080p, Normal interface size (50 px icons, 54 px frames) in the Account Vault and the Scribing
        // Station: both windows put their grids at the same places from the emblem's centre, the right one 266 px right
        // of the left one, whatever their width.
        private const double LeftPaneRight = 1.43, PanesDown = 2.56, RightPaneRight = 6.75, RightPaneDown = 2.6;
        // The right pane's first slot can be a few pixels further either way than the left one's.
        private const double RightPaneSlack = 0.2;

        /// <summary>Every kind, by <see cref="WindowKind"/>.</summary>
        public static WindowSpec[] All(BgraImage inventoryEmblem, BgraImage vaultEmblem, BgraImage craftingEmblem, BgraImage sellTab,
            BgraImage vendorEmblem, BgraImage heroEmblem) => new[]
        {
            new WindowSpec
            {
                Kind = WindowKind.Inventory, Name = "inventory", Emblem = inventoryEmblem, EmblemPerIcon = InventoryEmblemPerIcon,
                Buttons = ButtonAnchor.Deposit, CloseByDeposit = true,
                Panes = new[] { new PaneSpec { Kind = PaneKind.Character, FirstRight = 1.2, FirstDown = 2.91 } },
            },
            new WindowSpec
            {
                Kind = WindowKind.AccountVault, Name = "Account Vault", Emblem = vaultEmblem, EmblemPerIcon = 74 / 50.0,
                Buttons = ButtonAnchor.Cog, Panes = TwoPanes(),
            },
            new WindowSpec
            {
                Kind = WindowKind.Workstation, Name = "crafting station", Emblem = craftingEmblem, EmblemPerIcon = 94 / 50.0,
                Buttons = ButtonAnchor.Cog, Panes = TwoPanes(),
            },
            new WindowSpec
            {
                // Measured at 1080p, Normal interface size: the tab's picture is 46 px (only the coins count, so the tab
                // is found chosen or not); rows 38 px with a 32 px icon 3 px in, their left edge 51 px right
                // of the tab's centre; tabs 44 px apart; the close button 20 px, 526 px right of the tab's centre and
                // 69 px above the first tab's. The sack at the window's top left (100 px at 14, 4 of the game's own 128 px
                // texture, asset 156032, less the specks beside it, which the window covers): the first tab 1 px right of
                // and 84 px below its centre, the same on five screenshots of vendors with one and three tabs above Sell.
                Kind = WindowKind.Vendor, Name = "vendor", Emblem = sellTab, EmblemPerIcon = 46 / 50.0, CoarseSize = 24,
                Title = vendorEmblem, TitlePerIcon = 100 / 50.0, TitleRight = 1 / 50.0, TitleDown = 84 / 50.0,
                Buttons = ButtonAnchor.Close, Check = (image, spot) => SellTabBackground(image, spot) != null,
                ListShown = (image, spot) => SellTabBackground(image, spot) == true,
                List = new ListSpec
                {
                    Left = 51 / 50.0, RowHeight = 38 / 50.0, IconSize = 32 / 50.0, IconInset = 3 / 50.0,
                    CloseRight = 526 / 50.0, CloseUp = 69 / 50.0, TabPitch = 44 / 50.0, MaxTabsAbove = 10, CloseSize = 20 / 50.0,
                },
            },
            new WindowSpec
            {
                // Measured at 1080p, Normal interface size, on two screenshots with the window in different places: the
                // emblem's picture is 80 px (the sword and shield, the window's frame behind them see-through); the grid's
                // first frame 74.5 px right of and 192.5 px below its centre, 54 px frames 59 px apart, four columns,
                // with the worn gear's column from 319 px right of the first slot's centre (read up to 309 px right of
                // the emblem's); the close button (20 px, as the vendor's) 953.5 px right of and 5.5 px below it.
                Kind = WindowKind.Hero, Name = "Hero", Emblem = heroEmblem, EmblemPerIcon = 80 / 50.0,
                Buttons = ButtonAnchor.FixedClose, CloseRight = 953.5 / 50, CloseDown = 5.5 / 50, CornerMarks = true,
                PanesShown = EquipmentTabChosen,
                Panes = new[]
                {
                    new PaneSpec { Kind = PaneKind.Equipment, FirstRight = 74.5 / 50, FirstDown = 192.5 / 50, Pitch = 59 / 50.0, Right = 309 / 50.0 },
                },
            },
        };

        // The Hero window's first tab (Equipment, its helmet) is lit brown while chosen (RGB about 75–90, 45–50, 10–20
        // at 1080p), black (0) like every other tab while not. Patches left and right of the helmet, in icon sizes from
        // the emblem's centre.
        private static readonly (double right, double down)[] EquipmentTabPatches = { (-0.2, 1.32), (0.44, 1.32), (-0.2, 1.76), (0.44, 1.76) };

        /// <summary>Whether the Hero window's Equipment tab is chosen: its tab's background brown at every patch.</summary>
        private static bool EquipmentTabChosen(BgraImage image, WindowSpot spot)
        {
            int icon = spot.Icon, patch = Math.Max(2, (int)Math.Round(icon * 0.06));
            foreach (var (right, down) in EquipmentTabPatches)
            {
                int left = spot.EmblemX + (int)Math.Round(icon * right), top = spot.EmblemY + (int)Math.Round(icon * down);
                if (left < 0 || top < 0 || left + patch > image.Width || top + patch > image.Height) return false;
                long r = 0, b = 0;
                for (int y = top; y < top + patch; y++)
                    for (int x = left; x < left + patch; x++)
                    {
                        int i = (y * image.Width + x) * 4;
                        b += image.Pixels[i];
                        r += image.Pixels[i + 2];
                    }
                int n = patch * patch;
                if (r / n < 40 || r / n < b / n + 25) return false;
            }
            return true;
        }

        // The chosen tab's background is a see-through grey (55–70 at 1080p over a dark wall, its corners within 12 of
        // each other); the others' is black. Anything else round coins (the same picture in a skill slot is on black
        // with a frame; on the world, the corners differ) isn't the tab.
        private const int ChosenTabMinBrightness = 25, UnchosenTabMaxBrightness = 8, ChosenTabSpread = 40;

        /// <summary>
        /// Whether the Sell tab is chosen, from its background at the four corners inside the tab, clear of the coins:
        /// true if they're all the chosen tab's grey, false if they're all black, null if neither (not the tab, or off the picture).
        /// </summary>
        private static bool? SellTabBackground(BgraImage image, WindowSpot spot)
        {
            int size = spot.EmblemSize, left = spot.EmblemX - size / 2, top = spot.EmblemY - size / 2;
            // In the picture's own pixels (46 px): the corners' 6 px squares from 6 and 36 across, 4 and 36 down.
            int Px(double at) => (int)Math.Round(at * size / 46.0);
            int min = int.MaxValue, max = int.MinValue;
            foreach (double x in new[] { 6.0, 36.0 })
                foreach (double y in new[] { 4.0, 36.0 })
                {
                    long sum = 0;
                    int count = 0;
                    for (int dy = 0; dy < Px(6); dy++)
                        for (int dx = 0; dx < Px(6); dx++)
                        {
                            int px = left + Px(x) + dx, py = top + Px(y) + dy;
                            if (px < 0 || py < 0 || px >= image.Width || py >= image.Height) return null;
                            int i = (py * image.Width + px) * 4;
                            sum += image.Pixels[i] + image.Pixels[i + 1] + image.Pixels[i + 2];
                            count += 3;
                        }
                    if (count == 0) return null;
                    int corner = (int)(sum / count);
                    min = Math.Min(min, corner);
                    max = Math.Max(max, corner);
                }
            if (max <= UnchosenTabMaxBrightness) return false;
            if (min >= ChosenTabMinBrightness && max - min <= ChosenTabSpread) return true;
            return null;
        }

        // As InventorySpot's: the emblem is drawn 100 px where the slot is 67 (the picture itself is 80 px, its size at Normal).
        private const double InventoryEmblemPerIcon = 100 / 67.0;

        private static PaneSpec[] TwoPanes() => new[]
        {
            new PaneSpec { Kind = PaneKind.Character, FirstRight = LeftPaneRight, FirstDown = PanesDown },
            new PaneSpec { Kind = PaneKind.Vault, FirstRight = RightPaneRight, FirstDown = RightPaneDown, Slack = RightPaneSlack },
        };
    }

    /// <summary>
    /// Where a window is, from its emblem, in pixels from the top left of the game's client area. Only valid for a
    /// client area of the same size.
    /// </summary>
    internal sealed class WindowSpot
    {
        // The cog at the right end of the right pane's search box: its picture (24 px with a see-through margin round
        // the 20 px cog) is this share of an icon, its centre this many icons above the right pane's first slot. The
        // window's close button is this far above the cog: the overlay's buttons go left of it, in the title bar, clear
        // of the search box and the material storage's Find Material Type list.
        private const double CogPerIcon = 24 / 50.0, CogUp = 1.61, CloseUp = 0.85;

        public WindowSpec Spec;
        /// <summary>The emblem's centre and size as drawn.</summary>
        public int EmblemX, EmblemY, EmblemSize;
        public int ClientWidth, ClientHeight;

        /// <summary>An item icon's size, in pixels, from the emblem's.</summary>
        public int Icon => (int)Math.Round(EmblemSize / Spec.EmblemPerIcon);

        /// <summary>A pane's first slot's centre.</summary>
        public Point First(PaneSpec pane) =>
            new Point(EmblemX + (int)Math.Round(Icon * pane.FirstRight), EmblemY + (int)Math.Round(Icon * pane.FirstDown));

        /// <summary>A pane's known distance from one slot to the next, in pixels; 0 where it's worked out from the frames.</summary>
        public int Step(PaneSpec pane) => pane.Pitch <= 0 ? 0 : (int)Math.Round(Icon * pane.Pitch);

        /// <summary>For <see cref="ButtonAnchor.FixedClose"/>: where the close button's centre should be.</summary>
        public Point FixedClose => new Point(EmblemX + (int)Math.Round(Icon * Spec.CloseRight), EmblemY + (int)Math.Round(Icon * Spec.CloseDown));

        /// <summary>How far either side of its place a pane's first slot is looked for.</summary>
        public int Slack(PaneSpec pane) => pane.Slack <= 0 ? 4 : Math.Max(4, (int)Math.Round(Icon * pane.Slack));

        /// <summary>Right of this nothing of the pane is read: its own limit, or the next pane's first slot, less half a slot; -1 for none.</summary>
        public int MaxRight(int pane)
        {
            if (Spec.Panes[pane].Right > 0) return EmblemX + (int)Math.Round(Icon * Spec.Panes[pane].Right);
            if (pane + 1 >= Spec.Panes.Length) return -1;
            return First(Spec.Panes[pane + 1]).X - Icon * 3 / 4;
        }

        /// <summary>
        /// Left of and above this nothing of the window is read: its grids and buttons are right of and below the emblem;
        /// a list's window reaches up to its close button, above the tabs.
        /// </summary>
        public Point RegionTopLeft => new Point(Math.Max(0, EmblemX - EmblemSize),
            Math.Max(0, Spec.List == null ? EmblemY - EmblemSize : CloseCentreY(Spec.List.MaxTabsAbove) - Icon));

        /// <summary>The close button's centre's height with this many tabs above the emblem's.</summary>
        private int CloseCentreY(int tabsAbove) =>
            EmblemY - (int)Math.Round(Icon * (Spec.List.CloseUp + Spec.List.TabPitch * tabsAbove));

        /// <summary>A list's close button's size as drawn.</summary>
        public int CloseButtonSize => (int)Math.Round(Icon * Spec.List.CloseSize);

        /// <summary>
        /// The rows the close button's centre may be on, one band for each number of tabs the vendor may have above the
        /// Sell tab, a few pixels either way; each from just right of the tabs to the client area's edge, as the window's
        /// width isn't known.
        /// </summary>
        public IEnumerable<Rectangle> CloseCentreBands()
        {
            if (Spec.List == null) yield break;
            int slack = Math.Max(3, (int)Math.Round(Icon * 0.08)), left = EmblemX + Icon * 2;
            for (int k = 0; k <= Spec.List.MaxTabsAbove; k++)
            {
                int y = CloseCentreY(k);
                if (y + slack < 0) yield break;
                yield return Rectangle.FromLTRB(left, Math.Max(0, y - slack), ClientWidth, Math.Min(ClientHeight, y + slack + 1));
            }
        }

        /// <summary>Where a list's close button would be if the window is as wide as it was measured, for its tab count.</summary>
        public int ExpectedCloseX => EmblemX + (int)Math.Round(Icon * Spec.List.CloseRight);

        /// <summary>The list's rows' left edge, their height, and their icons' size and inset.</summary>
        public (int left, int rowHeight, int icon, int inset) ListGeometry
        {
            get
            {
                var list = Spec.List;
                return (EmblemX + (int)Math.Round(Icon * list.Left), (int)Math.Round(Icon * list.RowHeight),
                    (int)Math.Round(Icon * list.IconSize), Math.Max(1, (int)Math.Round(Icon * list.IconInset)));
            }
        }

        /// <summary>The same place as the inventory's own <see cref="InventorySpot"/>, for the Deposit All Materials button.</summary>
        public InventorySpot Inventory => new InventorySpot
        {
            EmblemX = EmblemX, EmblemY = EmblemY, EmblemSize = EmblemSize, ClientWidth = ClientWidth, ClientHeight = ClientHeight,
        };

        /// <summary>The cog's size as drawn.</summary>
        public int CogSize => (int)Math.Round(Icon * CogPerIcon);

        /// <summary>The strip to look for the cog in: the right pane's search box row, from its first slot to the client area's edge.</summary>
        public Rectangle CogStrip
        {
            get
            {
                if (Spec.Panes.Length < 2) return Rectangle.Empty;
                var first = First(Spec.Panes[Spec.Panes.Length - 1]);
                int centre = first.Y - (int)Math.Round(Icon * CogUp);
                int left = Math.Max(0, first.X), top = Math.Max(0, centre - Icon / 2), bottom = Math.Min(ClientHeight, centre + Icon / 2);
                return new Rectangle(left, top, Math.Max(0, ClientWidth - left), Math.Max(0, bottom - top));
            }
        }

        /// <summary>Where the overlay's buttons go right of, for a cog found here: the close button's place above it.</summary>
        public Rectangle ButtonsBesideCog(Rectangle cog)
        {
            int up = (int)Math.Round(Icon * CloseUp);
            return new Rectangle(cog.X, cog.Y - up, cog.Width, cog.Height);
        }

        public bool StillAt(BgraImage image, double tolerance) =>
            ClientWidth == image.Width && ClientHeight == image.Height
            && IconFinder.ScoreAt(image, Spec.Emblem, EmblemX, EmblemY, EmblemSize, slotMask: false) <= tolerance
            && (Spec.Check == null || Spec.Check(image, this));

        /// <summary>The emblem's expected size for the interface size and DPI scaling now.</summary>
        public static int ExpectedEmblemSize(WindowSpec spec) => (int)Math.Round(InventorySpot.ExpectedIconSize() * spec.EmblemPerIcon);

        /// <summary>The best match for the window's emblem anywhere in the picture, whatever its score; null if nothing looks like it.</summary>
        /// <param name="accept">Only a place this accepts is found; null accepts any.</param>
        public static IconMatch? Search(BgraImage image, WindowSpec spec, double sizeSpread, double goodEnough, Func<IconMatch, bool> accept = null) =>
            IconFinder.Find(image, spec.Emblem, ExpectedEmblemSize(spec), slotMask: false, sizeSpread: sizeSpread, goodEnough: goodEnough, accept: accept,
                coarseSize: spec.CoarseSize);

        /// <summary>
        /// The window's emblem found from its title emblem (<see cref="WindowSpec.Title"/>): the title's looked for
        /// anywhere, then the emblem at each place it can be below it, one for each number of tabs above it, a few pixels
        /// either way. The best of those <paramref name="accept"/> takes; null if the title isn't there or none is.
        /// </summary>
        public static IconMatch? SearchByTitle(BgraImage image, WindowSpec spec, double sizeSpread, double tolerance, double goodEnough, Func<IconMatch, bool> accept)
        {
            if (spec.Title == null || spec.List == null) return null;
            int expected = (int)Math.Round(InventorySpot.ExpectedIconSize() * spec.TitlePerIcon);
            if (!(IconFinder.Find(image, spec.Title, expected, slotMask: false, sizeSpread: sizeSpread, goodEnough: goodEnough) is IconMatch title)
                || title.Score > tolerance) return null;

            double icon = title.Size / spec.TitlePerIcon;
            int size = (int)Math.Round(icon * spec.EmblemPerIcon), reach = Math.Max(2, (int)Math.Round(icon * 0.06));
            int x = title.X + (int)Math.Round(icon * spec.TitleRight);
            IconMatch? best = null;
            for (int k = 0; k <= spec.List.MaxTabsAbove; k++)
            {
                int y = title.Y + (int)Math.Round(icon * (spec.TitleDown + spec.List.TabPitch * k));
                IconMatch? here = null;
                for (int s = size - 1; s <= size + 1; s++)
                    for (int dy = -reach; dy <= reach; dy++)
                        for (int dx = -reach; dx <= reach; dx++)
                        {
                            double score = IconFinder.ScoreAt(image, spec.Emblem, x + dx, y + dy, s, slotMask: false);
                            if (here == null || score < here.Value.Score) here = new IconMatch(x + dx, y + dy, s, score);
                        }
                if (here is IconMatch m && m.Score <= tolerance && (best == null || m.Score < best.Value.Score) && accept(m)) best = m;
            }
            return best;
        }

        public static WindowSpot At(WindowSpec spec, IconMatch match, BgraImage image) => new WindowSpot
        {
            Spec = spec, EmblemX = match.X, EmblemY = match.Y, EmblemSize = match.Size, ClientWidth = image.Width, ClientHeight = image.Height,
        };
    }
}
