using System;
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
    }

    /// <summary>Which windows a scan looks for.</summary>
    [Flags]
    internal enum WindowKinds
    {
        None = 0,
        Inventory = 1 << WindowKind.Inventory,
        AccountVault = 1 << WindowKind.AccountVault,
        Workstation = 1 << WindowKind.Workstation,
        /// <summary>The windows the Interact Key opens.</summary>
        Vaults = AccountVault | Workstation,
        All = Inventory | AccountVault | Workstation,
    }

    /// <summary>What a pane's grid shows.</summary>
    internal enum PaneKind
    {
        /// <summary>The character's bags.</summary>
        Character,
        /// <summary>The bank or the material storage, whichever of the vault's tabs is chosen.</summary>
        Vault,
    }

    /// <summary>One grid of slots in a window, placed from the window's emblem.</summary>
    internal sealed class PaneSpec
    {
        public PaneKind Kind;
        /// <summary>The first slot's centre from the emblem's centre, in icon sizes (<see cref="WindowSpot.Icon"/>).</summary>
        public double FirstRight, FirstDown;
        /// <summary>How far either side of its place the first slot is looked for, in icon sizes; 0: 4 px, as the inventory's.</summary>
        public double Slack;
    }

    /// <summary>A kind of window: how to find it, and where its grids are.</summary>
    internal sealed class WindowSpec
    {
        public WindowKind Kind;
        public WindowKinds Flag => (WindowKinds)(1 << (int)Kind);
        /// <summary>For the log and the screenshots.</summary>
        public string Name;
        /// <summary>The emblem at the window's top left, cropped from the game with the background see-through.</summary>
        public BgraImage Emblem;
        /// <summary>The emblem picture's size as drawn, in icon sizes.</summary>
        public double EmblemPerIcon;
        /// <summary>The grids, the left one first; a second one is right of the first, which is read only up to it.</summary>
        public PaneSpec[] Panes;
        /// <summary>The overlay's buttons go by the Deposit All Materials button (the inventory), else by the right pane's cog.</summary>
        public bool HasDeposit;

        // Measured at 1080p, Normal interface size (50 px icons, 54 px frames) in the Account Vault and the Scribing
        // Station: both windows put their grids at the same places from the emblem's centre, the right one 266 px right
        // of the left one, whatever their width.
        private const double LeftPaneRight = 1.43, PanesDown = 2.56, RightPaneRight = 6.75, RightPaneDown = 2.6;
        // The right pane's first slot can be a few pixels further either way than the left one's.
        private const double RightPaneSlack = 0.2;

        /// <summary>The three kinds, by <see cref="WindowKind"/>.</summary>
        public static WindowSpec[] All(BgraImage inventoryEmblem, BgraImage vaultEmblem, BgraImage craftingEmblem) => new[]
        {
            new WindowSpec
            {
                Kind = WindowKind.Inventory, Name = "inventory", Emblem = inventoryEmblem, EmblemPerIcon = InventoryEmblemPerIcon, HasDeposit = true,
                Panes = new[] { new PaneSpec { Kind = PaneKind.Character, FirstRight = 1.2, FirstDown = 2.91 } },
            },
            new WindowSpec
            {
                Kind = WindowKind.AccountVault, Name = "Account Vault", Emblem = vaultEmblem, EmblemPerIcon = 74 / 50.0,
                Panes = TwoPanes(),
            },
            new WindowSpec
            {
                Kind = WindowKind.Workstation, Name = "crafting station", Emblem = craftingEmblem, EmblemPerIcon = 94 / 50.0,
                Panes = TwoPanes(),
            },
        };

        // As InventorySpot's: the emblem picture is 52 px where the slot is 67.
        private const double InventoryEmblemPerIcon = 52 / 67.0;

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

        /// <summary>How far either side of its place a pane's first slot is looked for.</summary>
        public int Slack(PaneSpec pane) => pane.Slack <= 0 ? 4 : Math.Max(4, (int)Math.Round(Icon * pane.Slack));

        /// <summary>Right of this nothing of the pane is read: the next pane's first slot, less half a slot; -1 for the last pane.</summary>
        public int MaxRight(int pane)
        {
            if (pane + 1 >= Spec.Panes.Length) return -1;
            return First(Spec.Panes[pane + 1]).X - Icon * 3 / 4;
        }

        /// <summary>Left of and above this nothing of the window is read: its grids and buttons are right of and below the emblem.</summary>
        public Point RegionTopLeft => new Point(Math.Max(0, EmblemX - EmblemSize), Math.Max(0, EmblemY - EmblemSize));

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
            && IconFinder.ScoreAt(image, Spec.Emblem, EmblemX, EmblemY, EmblemSize, slotMask: false) <= tolerance;

        /// <summary>The emblem's expected size for the interface size and DPI scaling now.</summary>
        public static int ExpectedEmblemSize(WindowSpec spec) => (int)Math.Round(InventorySpot.ExpectedIconSize() * spec.EmblemPerIcon);

        /// <summary>The best match for the window's emblem anywhere in the picture, whatever its score; null if nothing looks like it.</summary>
        public static IconMatch? Search(BgraImage image, WindowSpec spec, double sizeSpread, double goodEnough) =>
            IconFinder.Find(image, spec.Emblem, ExpectedEmblemSize(spec), slotMask: false, sizeSpread: sizeSpread, goodEnough: goodEnough);

        public static WindowSpot At(WindowSpec spec, IconMatch match, BgraImage image) => new WindowSpot
        {
            Spec = spec, EmblemX = match.X, EmblemY = match.Y, EmblemSize = match.Size, ClientWidth = image.Width, ClientHeight = image.Height,
        };
    }
}
