using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Blish_HUD;
using Blish_HUD.Content;
using Blish_HUD.Controls;
using Blish_HUD.Graphics.UI;
using Blish_HUD.Input;
using Blish_HUD.Modules;
using Blish_HUD.Settings;
using Bytex.InventoryCleanup.Advice;
using Bytex.InventoryCleanup.Data;
using Bytex.InventoryCleanup.Overlay;
using Bytex.InventoryCleanup.UI;
using Bytex.ModuleShared;
using Gw2Sharp.WebApi.V2.Models;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace Bytex.InventoryCleanup
{
    /// <summary>What clicking the corner icon does.</summary>
    public enum IconAction
    {
        [Description("Open Inventory Cleanup")] OpenWindow,
        [Description("Open Search")] OpenSearch,
        [Description("Toggle Display in Inventory")] ToggleDisplayInInventory,
        [Description("Open Settings")] OpenSettings,
        [Description("Nothing")] Nothing,
    }

    /// <summary>Which Trading Post price items are valued at.</summary>
    public enum PriceBasis
    {
        [Description("Sell Listing")] SellListing,
        [Description("Instant Sell")] InstantSell,
    }

    /// <summary>How the window lays out a character's bags.</summary>
    public enum BagView
    {
        /// <summary>Each bag under its heading, as the game's Show Bags.</summary>
        [Description("Show Bags")] ShowBags,
        /// <summary>Every slot in one run, as the game with bags hidden.</summary>
        [Description("No Bags")] NoBags,
        /// <summary>Only the slots with an item, in one run.</summary>
        [Description("Collapsed")] Collapsed,
    }

    /// <summary>How the window lays out the bank.</summary>
    public enum BankView
    {
        /// <summary>Each bank tab under its heading.</summary>
        [Description("Show Tabs")] ShowTabs,
        /// <summary>Every slot in one run.</summary>
        [Description("No Tabs")] NoTabs,
        /// <summary>Only the slots with an item, in one run.</summary>
        [Description("Collapsed")] Collapsed,
    }

    [Export(typeof(Module))]
    public class InventoryCleanupModule : Module, ICleanupHost
    {
        private static readonly Logger Logger = Logger.GetLogger<InventoryCleanupModule>();
        public const string ModuleName = "Inventory Cleanup";

        private SettingEntry<KeyBinding> _openKey;
        private SettingEntry<bool> _focusSearch;
        private SettingEntry<KeyBinding> _searchKey;
        private SettingEntry<SearchGrouping> _searchGrouping;
        private SettingEntry<bool> _searchDescriptions;
        private SettingEntry<bool> _searchEquipped;
        private SettingEntry<bool> _searchBags;
        private SettingEntry<bool> _searchArmory;
        private SettingEntry<bool> _searchTradingPost;
        private SettingEntry<int> _refreshMinutes;
        private SettingEntry<MarkerStyle> _windowMarkerStyle;
        private SettingEntry<int> _iconSize;
        private SettingEntry<int> _tooltipOffset;
        private SettingEntry<bool> _searchShowAdvice;
        private AdviceShownSettings _searchAdvice;
        /// <summary>
        /// One overlay's settings: whether it's allowed at all, whether its markers are on (the bag button's toggle), how
        /// they look, and which advice they show.
        /// </summary>
        private sealed class OverlaySettings
        {
            public Overlays Overlay;
            public SettingEntry<bool> Allowed;
            public SettingEntry<bool> On;
            public SettingEntry<MarkerStyle> Style;
            public SettingEntry<bool> ShowLine;
            public SettingEntry<bool> NotifyNotFound;
            public AdviceShownSettings Advice;

            /// <summary>Its own settings, greyed out while it isn't allowed.</summary>
            public IEnumerable<SettingEntry> Dependent() =>
                new SettingEntry[] { On, Style, ShowLine, NotifyNotFound }.Concat(Advice.Entries);
        }

        // Inventory, Bank, Material Storage, Vendor, Hero, as OverlayNames.Each.
        private OverlaySettings[] _overlaySettings;
        // Hidden: the old single Display in Inventory setting's value has been copied to every overlay's toggle.
        private SettingEntry<bool> _overlaysMigrated;
        // Hidden: the old Marker Style, Show Advice by the Cursor, Tell Me When the Inventory Isn't Found (now the
        // inventory's, under their old keys) and Hide Markers for Keep and No Advice have been copied to every overlay.
        private SettingEntry<bool> _overlayLooksMigrated;
        // Hidden, only for that copy: the old Hide Markers for Keep and No Advice.
        private SettingEntry<bool> _oldHideKeep;
        private SettingEntry<bool> _showToggle;
        private SettingEntry<int> _closePause;
        private SettingEntry<KeyBinding> _displayKey;
        private SettingEntry<KeyBinding> _inventoryKey;
        private SettingEntry<KeyBinding> _interactKey;
        private SettingEntry<KeyBinding> _heroKey;
        // The game's Escape, which closes its windows; not a setting, as the game's can't be changed.
        private readonly KeyBinding _escapeKey = new KeyBinding(Keys.Escape) { BlockSequenceFromGw2 = false };
        private SettingEntry<bool> _registerCornerIcon;
        private SettingEntry<IconAction> _iconLeftClick;
        private SettingEntry<IconAction> _iconRightClick;
        private SettingEntry<PriceBasis> _priceBasis;
        private SettingEntry<int> _sellThreshold;
        private SettingEntry<int> _extractAbove;
        private SettingEntry<int> _salvageYield;
        private SettingEntry<int> _salvageFrom;
        private SettingEntry<int> _refineAbove;
        private SettingEntry<int> _storageSize;
        private SettingEntry<bool> _useWiki;
        private SettingEntry<bool> _saveScreenshots;
        private SettingEntry<bool> _logOverlayDetails;
        // Hidden: the window's View dropdown for a character, remembered between sessions.
        private SettingEntry<BagView> _bagView;
        private SettingEntry<BankView> _bankView;

        private Texture2D _icon;
        private Texture2D _icon32;
        private Texture2D _iconHover32;
        private Texture2D _refreshArrows;
        private Texture2D _searchIcon;
        private Texture2D _savedSearchIcon;
        // The game's Inventory menu icon (asset 157098), bundled: loaded from Blish HUD's asset cache it sometimes didn't show.
        private Texture2D _inventoryIcon;
        // The game's bag (asset 156670), bundled for the same reason: material storage's icon in the window.
        private Texture2D _bagIcon;
        // The window's Walkthrough, Shared Slots and Bank icons (assets 156909, 155048 and 1078535), bundled likewise.
        private Texture2D _walkthroughIcon;
        private Texture2D _sharedSlotsIcon;
        private Texture2D _bankIcon;
        private Texture2D _tradingPostIcon;
        private SavedSearches _savedSearches;
        private ExternalLinks _links;
        private RegisteredCornerIcon _cornerIcon;
        private SettingsWindow _settingsWindow;
        private SettingsUsedWhen _displaySettings;
        private SettingsUsedWhen _inventorySettings;
        private readonly List<SettingsUsedWhen> _overlayToggleSettings = new List<SettingsUsedWhen>();
        private CleanupWindow _window;
        private InventoryOverlay _overlay;
        private InventoryWatcher _watcher;
        private RefreshButton _refreshButton;
        private DisplayToggleButton _toggleButton;
        private IconCache _iconCache;
        private string _directory;
        private readonly Dictionary<int, AsyncTexture2D> _icons = new Dictionary<int, AsyncTexture2D>();
        // Icons asked for and not loaded yet: their asset, render service URL and the texture handed out, filled in when it loads.
        private readonly Queue<(int asset, string url, AsyncTexture2D shown)> _iconQueue = new Queue<(int, string, AsyncTexture2D)>();
        // Blish HUD's own textures for the icons, kept: it holds them only weakly.
        private readonly List<AsyncTexture2D> _iconSources = new List<AsyncTexture2D>();
        // Icons the module made itself, when Blish HUD's asset cache couldn't give them; disposed in Unload. Locked: added off the update thread.
        private readonly List<Texture2D> _ownIcons = new List<Texture2D>();
        // How many icons start loading each frame. Blish HUD decodes each on a task of its own that holds the graphics
        // device while it does: asking for material storage's 400-odd at once held up drawing for a moment.
        private const int IconsPerFrame = 6;
        // An advice setting's change is worked out once it has been still this long (a slider sends every step).
        private static readonly TimeSpan ReadviseDelay = TimeSpan.FromMilliseconds(300);
        private DateTime? _readviseAt;

        private CleanupLoader Loader;
        private Overrides Overrides;

        CleanupLoader ICleanupHost.Loader => Loader;
        Overrides ICleanupHost.Overrides => Overrides;

        [ImportingConstructor]
        public InventoryCleanupModule([Import("ModuleParameters")] ModuleParameters moduleParameters) : base(moduleParameters)
        {
            Blocked.ModuleName = ModuleName;
        }

        protected override void DefineSettings(SettingCollection settings)
        {
            _openKey = settings.DefineSetting("OpenKey", new KeyBinding(),
                () => "Open Window Hotkey",
                () => "Opens or closes the Inventory Cleanup window: every character's bags, the bank and the material storage, with what to do with each item.");
            _focusSearch = settings.DefineSetting("FocusSearchOnOpen", false,
                () => "Focus the Search Box When Opened",
                () => "Put the cursor in the window's search box whenever the window opens, to start typing at once.");
            _searchKey = settings.DefineSetting("SearchKey", new KeyBinding(),
                () => "Search Hotkey",
                () => "Opens the window's Search with the cursor in the search box, to find an item anywhere on your account. Pressed while the Search is shown, closes the window.");
            _searchGrouping = settings.DefineSetting("SearchGrouping", SearchGrouping.ByPlace,
                () => "Group By",
                () => "How a new search groups what it finds. By Place: each place's items under its name. By Place, Merged: each item once in each place, its stacks added up. Merged: each item once, everywhere added up. Each search can change it.");
            _searchDescriptions = settings.DefineSetting("SearchDescriptions", false,
                () => "Search Descriptions",
                () => "Also find items whose description has the words, not only their name.");
            _searchEquipped = settings.DefineSetting("SearchEquippedGear", true,
                () => "Search Equipped Gear",
                () => "Find what your characters wear and wield, in every equipment template, and their gathering tools, with the runes, sigils and infusions in them.");
            _searchBags = settings.DefineSetting("SearchEquippedBags", true,
                () => "Search Equipped Bags",
                () => "Find the bags your characters carry, as well as what's in them.");
            _searchArmory = settings.DefineSetting("SearchLegendaryArmory", true,
                () => "Search Legendary Armory",
                () => "Find the legendary gear in your Legendary Armory. Needs the unlocks permission.");
            _searchTradingPost = settings.DefineSetting("SearchTradingPost", true,
                () => "Search Trading Post",
                () => "Find what's waiting in the Trading Post's delivery box, and your sell and buy orders. Needs the tradingpost permission.");
            _searchShowAdvice = settings.DefineSetting("SearchShowAdvice", true,
                () => "Show Advice by the Cursor",
                () => "While the cursor is over a result, its tooltip says what to do with the item and why. Off: the tooltip shows only the item, where it is and its prices.");
            _searchAdvice = new AdviceShownSettings(settings, "Search", Advices.All, _ => true,
                label => $"Mark results whose advice is {label}. Off: they're still found, without a marker.");
            _refreshMinutes = settings.DefineSlider("RefreshWhileOpenMinutes", 10,
                () => "Refresh While Open (Minutes)",
                () => "While the window is open, read your items again after this many minutes. The GW2 API updates them every few minutes.",
                3, 33);
            _windowMarkerStyle = settings.DefineSetting("WindowMarkerStyle", MarkerStyle.BorderAndMark,
                () => "Marker Style",
                () => "How the Inventory Cleanup window marks each item's advice. Border and Mark: a frame and the advice's letter in the bottom left corner. Border: a frame round the slot in the advice's colour. Dot: a circle in the slot's top left corner. Tint: the whole slot shaded. Off: no markers.");
            _iconSize = settings.DefineSlider("WindowIconSize", 42,
                () => "Item Icon Size",
                () => "How big item icons are in the Inventory Cleanup window, in pixels: in each place, the Search, the Trading Post and the walkthrough.",
                30, 80);
            _tooltipOffset = settings.DefineSlider("TooltipOffset", HintBox.CursorOffset,
                () => "Tooltip Offset",
                () => "How far below and right of the cursor item tooltips (in the Inventory Cleanup window) and the advice by the cursor (in the game's windows) are shown. Near the screen's right or bottom edge they go to the cursor's other side, as far away. While another module's hint is shown, they go below it.",
                0, 100);
            var tooltipOffset = _tooltipOffset;
            CursorTooltip.Offset = () => tooltipOffset.Value;
            _overlaySettings = new[]
            {
                // The inventory's look keeps the keys of the settings every overlay once shared.
                DefineOverlay(settings, Overlays.Inventory, "Inventory", "InventoryOverlay", "DisplayInInventory",
                    "MarkerStyle", "ShowAdviceLine", "NotifyInventoryNotFound", "the Inventory",
                    "Mark the slots of the game's own inventory by what to do with each item, while it's open. Works with bags shown or hidden, and while scrolled. Off: the inventory isn't looked for, and no markers or buttons are shown in it.",
                    "Whether the inventory's markers are shown now. The bag left of its Deposit All Materials button turns them on and off.",
                    "After a look for the inventory finds nothing, say so. For checking Inventory Key."),
                DefineOverlay(settings, Overlays.Bank, "Bank", "BankOverlay", "ShowBankMarkers",
                    null, null, null, "the Vault or Station",
                    "Mark the bank in the Account Vault and crafting stations, and your bags beside it, while their Bank tab is chosen. Off: they're never marked there; with Allow Material Storage Overlay off too, the vault and stations aren't looked for.",
                    "Whether the bank's markers (and your bags' beside it) are shown now. The bag left of the vault's or station's close button turns them on and off.",
                    "After a look for the Account Vault or a crafting station finds nothing, say so. For checking Interact Key."),
                DefineOverlay(settings, Overlays.MaterialStorage, "MaterialStorage", "MaterialStorageOverlay", "ShowMaterialStorageMarkers",
                    null, null, null, "the Vault or Station",
                    "Mark the material storage in the Account Vault and crafting stations, and your bags beside it, while their Material Storage tab is chosen. Off: they're never marked there; with Allow Bank Overlay off too, the vault and stations aren't looked for.",
                    "Whether the material storage's markers (and your bags' beside it) are shown now. The bag left of the vault's or station's close button turns them on and off.",
                    "After a look for the Account Vault or a crafting station finds nothing, say so. For checking Interact Key."),
                DefineOverlay(settings, Overlays.Vendor, "Vendor", "VendorOverlay", "ShowVendorMarkers",
                    null, null, null, "the Vendor",
                    "Mark the items on a vendor's Sell tab. Off: vendors aren't looked for, and no markers or buttons are shown at them.",
                    "Whether the vendor's markers are shown now. The bag left of the vendor's close button turns them on and off.",
                    "After a look for a vendor's window finds nothing, say so. For checking Interact Key."),
                DefineOverlay(settings, Overlays.Hero, "Hero", "HeroOverlay", "ShowHeroMarkers",
                    null, null, null, "the Hero Window",
                    "Mark the gear in your bags on the Hero window's Equipment tab. Off: the Hero window isn't looked for, and no markers or buttons are shown in it.",
                    "Whether the Hero window's Equipment markers are shown now. The bag left of its close button turns them on and off.",
                    "After a look for the Hero window finds nothing, say so. For checking Hero Key."),
            };
            // The one Display in Inventory setting (now the inventory's toggle, under its old key) turned on every window:
            // a player who had it on keeps every overlay on.
            _overlaysMigrated = settings.DefineSetting("OverlayTogglesMigrated", false, () => "", () => "");
            if (!_overlaysMigrated.Value)
            {
                if (_overlaySettings[0].On.Value)
                    foreach (var o in _overlaySettings) o.On.Value = true;
                _overlaysMigrated.Value = true;
            }
            // Every overlay once shared one Marker Style, Show Advice by the Cursor, Tell Me When the Inventory Isn't
            // Found and Hide Markers for Keep and No Advice: each starts with what the player had.
            _oldHideKeep = settings.DefineSetting("HideKeepMarkers", true, () => "", () => "");
            _overlayLooksMigrated = settings.DefineSetting("OverlayLooksMigrated", false, () => "", () => "");
            if (!_overlayLooksMigrated.Value)
            {
                var inventory = _overlaySettings[0];
                foreach (var o in _overlaySettings)
                {
                    o.Style.Value = inventory.Style.Value;
                    o.ShowLine.Value = inventory.ShowLine.Value;
                    o.NotifyNotFound.Value = inventory.NotifyNotFound.Value;
                    foreach (var kind in new[] { AdviceKind.Keep, AdviceKind.NoAdvice, AdviceKind.Equipped })
                        o.Advice.Set(kind, !_oldHideKeep.Value);
                }
                _overlayLooksMigrated.Value = true;
            }
            _showToggle = settings.DefineSetting("ShowDisplayToggle", true,
                () => "Show On and Off Button in Windows",
                () => "Show a bag left of the inventory's Deposit All Materials button (and the Account Vault's, crafting stations', vendors' and the Hero window's close button), as big as it, that turns that window's markers on and off. Off: turn them on and off here, with Toggle Display in Inventory Hotkey or the corner icon.");
            _displayKey = settings.DefineSetting("DisplayKey", new KeyBinding(),
                () => "Toggle Display in Inventory Hotkey",
                () => "Turns the markers of every window that's open on or off together. If some are on and some off, they all go the way most of them are; half and half, all off. With none open and every overlay off, turns them all on. Pressed while markers are on but no window is shown (the inventory opened at a vendor, or the bank opened by a click, say), looks for the inventory, the Account Vault, crafting stations, vendors and the Hero window again.");
            _inventoryKey = settings.DefineSetting("InventoryKey", new KeyBinding(Keys.I),
                () => "Inventory Key",
                () => "Your game's Inventory key. The inventory is looked for for a moment after you press it, and not otherwise, for its markers and its on and off button. With Allow Inventory Overlay off, or its Current Overlay Status and the button both off, it isn't looked for.");
            // A new key, so the shorter default reaches every player.
            _closePause = settings.DefineSlider("WindowClosePauseMs", 160,
                () => "Wait After Closing a Window (ms)",
                () => "When a window with markers or buttons shown is closed (Inventory Key for the inventory, Hero Key for the Hero window, Escape for any, or a click on its close button), they go at once, and the window is looked for again after this long, so it isn't found while it fades out. If it didn't close (the key was typed into chat, say), it's found again after the wait.",
                0, 2000);
            _interactKey = settings.DefineSetting("InteractKey", new KeyBinding(Keys.F),
                () => "Interact Key",
                () => "Your game's Interact key. The Account Vault, crafting stations and vendors are looked for for a moment after you press it (at a banker, a station or a vendor), and not otherwise. A window isn't looked for while its overlays aren't allowed, or are off with Show On and Off Button in Windows off too.");
            _heroKey = settings.DefineSetting("HeroKey", new KeyBinding(Keys.H),
                () => "Hero Key",
                () => "Your game's Hero key. The Hero window is looked for for a moment after you press it, and not otherwise; its gear is marked while its Equipment tab is chosen. With Allow Hero Equipment Overlay off, or its Current Overlay Status and the button both off, it isn't looked for.");
            _registerCornerIcon = settings.DefineSetting("RegisterCornerIcon", true,
                () => "Register Corner Icon",
                () => "Whether the module should register a corner icon. Off: open the window with Open Window Hotkey, and the settings with Settings on the module's page in Blish HUD's settings.");
            _iconLeftClick = settings.DefineSetting("IconLeftClick", IconAction.OpenWindow,
                () => "Corner Icon Left Click Action",
                () => "Defines the action of the corner icon when left clicked.");
            _iconRightClick = settings.DefineSetting("IconRightClick", IconAction.ToggleDisplayInInventory,
                () => "Corner Icon Right Click Action",
                () => "Defines the action of the corner icon when right clicked.");

            _priceBasis = settings.DefineSetting("PriceBasis", PriceBasis.SellListing,
                () => "Trading Post Price",
                () => "Sell Listing: what listing an item to sell gives, once someone buys it (the lowest sell listing). Instant Sell: what selling it to the highest buy order gives right away. Both after the Trading Post's 15 % fees.");
            _sellThreshold = settings.DefineSlider("SellThresholdSilver", 5,
                () => "Sell on Trading Post From (Silver)",
                () => "Advise the Trading Post only for items that bring at least this much each, after fees. Cheaper ones are better sold to a vendor or salvaged; they're advised for the Trading Post only when nothing else brings anything for them.",
                0, 100);
            _extractAbove = settings.DefineSlider("ExtractAboveSilver", 50,
                () => "Extract Upgrades From (Silver)",
                () => "Advise taking the runes, sigils and infusions out of gear first when together they sell for at least this much, after fees.",
                1, 1000);
            _salvageFrom = settings.DefineSlider("SalvageFromSilver", 0,
                () => "Salvage From (Silver)",
                () => "Advise salvaging gear only when the materials it gives are worth at least this much, by the salvage estimate. Cheaper gear is sold instead, or deleted if it can't be sold.",
                0, 100);
            _salvageYield = settings.DefineSlider("SalvageYield", 2,
                () => "Salvage Materials per Item",
                () => "How many materials salvaging one piece of fine or masterwork gear gives, on average, for the salvage estimate. Rare and exotic gear is reckoned by its Glob of Ectoplasm.",
                1, 5);
            _refineAbove = settings.DefineSlider("RefineAbove", 250,
                () => "Refine From",
                () => "Advise refining a material once you have at least this many, if what it refines into sells for more.",
                10, 2500);
            _storageSize = settings.DefineSlider("MaterialStorageSize", 0,
                () => "Material Storage Size",
                () => "How many of each material your material storage holds, in steps of 250. Auto: worked out from the most you have of any one material, as the API doesn't say.",
                0, 3000, step: 250);
            _useWiki = settings.DefineSetting("UseWiki", true,
                () => "Use the Wiki's Data",
                () => "Also ask the official wiki about your items: what salvaging gives, festivals, what can't be got again, Mystic Forge recipes that use them, and what's in containers. Off: advice from the GW2 API alone.");
            _saveScreenshots = settings.DefineSetting("SaveInventoryScreenshots", false,
                () => "Save Inventory Screenshots",
                () => "While any markers are on, save a picture of the inventory (or the vault, station or vendor) every few seconds with the slots it found framed, in the module's screenshots folder (the last 10). For reporting slots that are marked wrongly.");
            _logOverlayDetails = settings.DefineSetting("LogOverlayDetails", false,
                () => "Log Overlay Details",
                () => "While any markers are on, write what each look at the inventory (or the vault, station, vendor or Hero window) found and how long it took to Blish HUD's log. For reporting slots that are marked wrongly or markers that are slow.");
            _bagView = settings.DefineSetting("WindowBagView", BagView.Collapsed,
                () => "View",
                () => "How the Inventory Cleanup window lays out a character's bags. Show Bags: each bag under its heading, as the game's Show Bags does. No Bags: every slot in one run, as the game shows them with bags hidden. Collapsed: only the slots with an item, no empty ones.");
            _bankView = settings.DefineSetting("WindowBankView", BankView.ShowTabs,
                () => "Bank View",
                () => "How the Inventory Cleanup window lays out the bank. Show Tabs: each bank tab under its heading. No Tabs: every slot in one run. Collapsed: only the slots with an item, no empty ones.");
        }

        /// <param name="prefix">Starts the keys of its look's settings, unless given (<paramref name="styleKey"/> …).</param>
        /// <param name="window">The window, for Tell Me When … Isn't Found: "the Inventory".</param>
        private static OverlaySettings DefineOverlay(SettingCollection settings, Overlays overlay, string prefix, string allowedKey, string onKey,
            string styleKey, string lineKey, string notifyKey, string window, string allowedText, string onText, string notifyText)
        {
            string name = OverlayNames.Name(overlay);
            // The Hero window shows gear worn in other equipment templates (Currently Equipped); no other overlay has any.
            var kinds = overlay == Overlays.Hero ? Advices.All : Advices.All.Where(a => a != AdviceKind.Equipped);
            return new OverlaySettings
            {
                Overlay = overlay,
                Allowed = settings.DefineSetting(allowedKey, true, () => $"Allow {name} Overlay",
                    () => allowedText + " Its other settings are greyed out while it's off."),
                On = settings.DefineSetting(onKey, false, () => "Current Overlay Status",
                    () => onText + " Off: the window is still followed for its bag, but its slots aren't read."),
                Style = settings.DefineSetting(styleKey ?? prefix + "MarkerStyle", MarkerStyle.BorderAndMark,
                    () => "Marker Style",
                    () => $"How the {name} overlay marks each slot. Border and Mark: a frame and the advice's letter in the bottom left corner. Border: a frame round the slot in the advice's colour. Dot: a circle in the slot's top left corner. Tint: the whole slot shaded. Off: no markers, but hovering a slot still shows its advice if Show Advice by the Cursor is on."),
                ShowLine = settings.DefineSetting(lineKey ?? prefix + "ShowAdviceLine", true,
                    () => "Show Advice by the Cursor",
                    () => "While the cursor is over a marked slot, show what to do with the item and why, by the cursor, clear of the game's own tooltip."),
                NotifyNotFound = settings.DefineSetting(notifyKey ?? prefix + "NotifyNotFound", false,
                    () => $"Tell Me When {window} Isn't Found", () => notifyText),
                Advice = new AdviceShownSettings(settings, prefix, kinds, Advices.IsAction,
                    label => $"Mark items whose advice is {label}. Off: these items aren't even looked for in the window, which saves work."),
            };
        }

        /// <summary>The overlays allowed by their settings.</summary>
        private Overlays EnabledOverlays()
        {
            var overlays = Overlays.None;
            foreach (var o in _overlaySettings)
                if (o.Allowed.Value) overlays |= o.Overlay;
            return overlays;
        }

        /// <summary>The overlays whose markers are shown: allowed and turned on.</summary>
        private Overlays ShownOverlays()
        {
            var overlays = Overlays.None;
            foreach (var o in _overlaySettings)
                if (o.Allowed.Value && o.On.Value) overlays |= o.Overlay;
            return overlays;
        }

        /// <summary>
        /// The windows with anything to show: an allowed overlay that's on, or (with Show On and Off Button in Windows)
        /// off, for its button. The others aren't looked for.
        /// </summary>
        private WindowKinds WantedKinds()
        {
            var kinds = WindowKinds.None;
            foreach (var o in _overlaySettings)
                if (o.Allowed.Value && (o.On.Value || _showToggle.Value)) kinds |= OverlayNames.Windows(o.Overlay);
            return kinds;
        }

        /// <summary>The allowed overlays the window the overlay's buttons are by shows: what its bag button turns on and off.</summary>
        private Overlays ButtonOverlays() => (_overlay?.State?.ButtonOverlays ?? Overlays.None) & EnabledOverlays();

        public override IView GetSettingsView() => new OpenSettingsView(OpenSettingsWindow);

        /// <summary>The settings window's tabs. A new setting must be added to one, or it won't appear.</summary>
        private void AddSettingsTabs()
        {
            _settingsWindow.AddTab("General", SettingsWindow.Icons.General, () => new SettingsWithValuesView(
                new SettingsSection("Inventory Cleanup Window", new SettingEntry[] { _openKey, _windowMarkerStyle, _iconSize, _focusSearch, _refreshMinutes },
                    ("Open Inventory Cleanup", "Open the window with every character's bags, the bank and the material storage.", () => _window?.Open())),
                new SettingsSection("Search", new SettingEntry[] { _searchKey, _searchGrouping, _searchDescriptions, _searchEquipped, _searchBags, _searchArmory, _searchTradingPost, _searchShowAdvice },
                    ("Open Search", "Open the window's Search, to find an item anywhere on your account.", () => _window?.OpenSearch()))
                {
                    Groups = new[] { _searchAdvice.Group() },
                },
                new SettingsSection("Tooltips", new SettingEntry[] { _tooltipOffset }),
                new SettingsSection("Display in Inventory", new SettingEntry[] { _showToggle, _displayKey, _inventoryKey, _closePause, _interactKey, _heroKey }),
                new SettingsSection("Corner Icon", new SettingEntry[] { _registerCornerIcon, _iconLeftClick, _iconRightClick })));
            // Each overlay in a box of its own: whether it's allowed and on, how it looks, and which advice it shows.
            _settingsWindow.AddTab("Overlays", SettingsWindow.Icons.Inventory, () => new SettingsWithValuesView(
                _overlaySettings.Select(o => new SettingsSection(OverlayNames.Name(o.Overlay),
                    new SettingEntry[] { o.Allowed, o.On, o.Style, o.ShowLine, o.NotifyNotFound })
                {
                    Boxed = true,
                    Groups = new[] { o.Advice.Group() },
                }).ToArray()));
            _settingsWindow.AddTab("Advice", SettingsWindow.Icons.List, () =>
            {
                var view = new SettingsWithValuesView(
                    new SettingsSection("Prices", new SettingEntry[] { _priceBasis, _sellThreshold, _extractAbove }),
                    new SettingsSection("Salvaging, Refining and Storage", new SettingEntry[] { _salvageFrom, _salvageYield, _refineAbove, _storageSize }),
                    new SettingsSection("Data", new SettingEntry[] { _useWiki }));
                view.NamedValues[_storageSize] = new Dictionary<int, string> { [0] = "Auto" };
                return view;
            });
            _settingsWindow.AddTab("Kept Items", SettingsWindow.Icons.Chest, () => new SettingsWithValuesView(
                new SettingsSection("Kept Items", new SettingEntry[0])
                {
                    BuildExtra = panel => KeptItemsList.Build(panel, Overrides, Loader, IconOfKept),
                }));
            _settingsWindow.AddTab("Advanced", SettingsWindow.Icons.Wrench, () => new SettingsWithValuesView(
                new SettingsSection("Advanced", new SettingEntry[] { _saveScreenshots, _logOverlayDetails },
                    ("Open Screenshots Folder", "Open the folder Save Inventory Screenshots saves to.", OpenScreenshotsFolder),
                    ("Export All Advice", "Save every item's advice, reasons and prices as a spreadsheet (CSV) in the module's exports folder, and show it.", ExportAdvice))));
            _settingsWindow.AddTab("Information and Help", SettingsWindow.Icons.Info, () => new ModuleInfoView());
            _settingsWindow.AddTab("Updates", SettingsWindow.Icons.Updates, () => new ModuleUpdatesView());
        }

        /// <summary>Each overlay's two settings, in order.</summary>
        private IEnumerable<SettingEntry> OverlayEntries() => _overlaySettings.SelectMany(o => new SettingEntry[] { o.Allowed, o.On });

        /// <summary>
        /// How the markers of a window showing these overlays look: the first one's style; the advice line if any shows
        /// it; hidden only the advice every one of them hides (the vault before its tab is known shows both).
        /// </summary>
        private OverlayLook LookOf(Overlays overlays)
        {
            MarkerStyle? style = null;
            bool line = false;
            var hidden = AdviceSet.All;
            foreach (var o in _overlaySettings)
            {
                if ((overlays & o.Overlay) == 0) continue;
                style = style ?? o.Style.Value;
                line |= o.ShowLine.Value;
                hidden = hidden.Intersect(o.Advice.Hidden());
            }
            return style is MarkerStyle s ? new OverlayLook(s, line, hidden) : new OverlayLook(MarkerStyle.BorderAndMark, false, AdviceSet.None);
        }

        /// <summary>The overlays whose Tell Me When … Isn't Found is on.</summary>
        private Overlays NotifyingOverlays()
        {
            var overlays = Overlays.None;
            foreach (var o in _overlaySettings)
                if (o.NotifyNotFound.Value) overlays |= o.Overlay;
            return overlays;
        }

        /// <summary>"Couldn't find the inventory.", "Couldn't find the Account Vault, crafting station or vendor."</summary>
        private static string NotFoundText(WindowKinds kinds)
        {
            var names = new List<string>();
            if ((kinds & WindowKinds.Inventory) != 0) names.Add("inventory");
            if ((kinds & WindowKinds.AccountVault) != 0) names.Add("Account Vault");
            if ((kinds & WindowKinds.Workstation) != 0) names.Add("crafting station");
            if ((kinds & WindowKinds.Vendor) != 0) names.Add("vendor");
            if ((kinds & WindowKinds.Hero) != 0) names.Add("Hero window");
            string list = names.Count <= 1 ? names.FirstOrDefault() ?? "window"
                : string.Join(", ", names.Take(names.Count - 1)) + " or " + names[names.Count - 1];
            return $"Couldn't find the {list}.";
        }

        private void OpenSettingsWindow() => _settingsWindow?.Open(); // null until loaded

        protected override Task LoadAsync()
        {
            ModuleLifetime.Begin();
            _directory = ModuleParameters.DirectoriesManager.GetFullDirectoryPath("inventorycleanup");

            _icon = ModuleParameters.ContentsManager.GetTexture(@"textures\InventoryCleanup.png");
            _icon32 = ModuleParameters.ContentsManager.GetTexture(@"textures\InventoryCleanup-32.png");
            _iconHover32 = ModuleParameters.ContentsManager.GetTexture(@"textures\InventoryCleanupHover-32.png");
            _refreshArrows = ModuleParameters.ContentsManager.GetTexture(@"textures\RefreshArrows.png");
            _searchIcon = ModuleParameters.ContentsManager.GetTexture(@"textures\Search.png");
            _savedSearchIcon = ModuleParameters.ContentsManager.GetTexture(@"textures\SearchSaved.png");
            _inventoryIcon = ModuleParameters.ContentsManager.GetTexture(@"textures\Inventory.png");
            _bagIcon = ModuleParameters.ContentsManager.GetTexture(@"textures\Bag.png");
            _walkthroughIcon = ModuleParameters.ContentsManager.GetTexture(@"textures\Walkthrough.png");
            _sharedSlotsIcon = ModuleParameters.ContentsManager.GetTexture(@"textures\SharedSlots.png");
            _bankIcon = ModuleParameters.ContentsManager.GetTexture(@"textures\Bank.png");
            _tradingPostIcon = ModuleParameters.ContentsManager.GetTexture(@"textures\TradingPost.png");

            Overrides = new Overrides(_directory);
            Loader = new CleanupLoader(ModuleParameters.Gw2ApiManager, _directory, ModuleParameters.Manifest.Version.ToString(), Overrides,
                AdviceOptions, () => _useWiki.Value);
            _iconCache = new IconCache(_directory);
            _savedSearches = new SavedSearches(_directory);
            _links = new ExternalLinks(_directory);
            _window = new CleanupWindow(this, _icon, _searchIcon, _savedSearchIcon, _inventoryIcon, _bagIcon,
                _walkthroughIcon, _sharedSlotsIcon, _bankIcon, _tradingPostIcon);

            _refreshButton = new RefreshButton(_refreshArrows,
                () => Loader?.Loading == true ? Loader.FetchMessage ?? "Working out the advice again…" : null)
            {
                Parent = GameService.Graphics.SpriteScreen,
            };
            _refreshButton.Click += RefreshButton_Click;
            _toggleButton = new DisplayToggleButton(_bagIcon, ButtonOverlays, () => (ButtonOverlays() & ShownOverlays()) != Overlays.None)
            {
                Parent = GameService.Graphics.SpriteScreen,
            };
            _toggleButton.Click += ToggleButton_Click;
            _toggleButton.RightMouseButtonReleased += ToggleButton_RightClick;
            _overlay = new InventoryOverlay(LookOf, ShownOverlays,
                // Not for a window none of whose overlays is allowed (the vault's Bank tab with only Material Storage allowed).
                () => _showToggle.Value && ButtonOverlays() != Overlays.None)
            {
                Parent = GameService.Graphics.SpriteScreen,
                Refresh = _refreshButton,
                Toggle = _toggleButton,
            };
            _watcher = new InventoryWatcher(new WatchOptions
            {
                Shown = ShownOverlays,
                Wanted = WantedKinds,
                SaveScreenshots = () => _saveScreenshots.Value,
                ScreenshotDirectory = Path.Combine(_directory, "screenshots"),
                LogDetails = () => _logOverlayDetails.Value,
                Hidden = overlays => LookOf(overlays).Hidden,
                NotifyNotFound = NotifyingOverlays,
                NotFound = kinds => GameService.Overlay.QueueMainThreadUpdate(_ => Notify.Show(ModuleName, NotFoundText(kinds))),
            }, Loader, _iconCache,
                WindowSpec.All(LoadImage(@"textures\InventoryEmblem.png"), LoadImage(@"textures\VaultEmblem.png"), LoadImage(@"textures\CraftingEmblem.png"),
                    LoadImage(@"textures\VendorSellTab.png"), LoadImage(@"textures\VendorEmblem.png"), LoadImage(@"textures\HeroEmblem.png")),
                LoadImage(@"textures\DepositMaterials.png"), LoadImage(@"textures\PaneCog.png"), LoadImage(@"textures\CloseButton.png"), _overlay);
            _overlay.CursorNearGrid += _watcher.CursorCameNear;
            _overlay.HoveredSlotChanged += _watcher.HoveredSlotChanged;
            _watcher.Start();

            _cornerIcon = new RegisteredCornerIcon(ModuleParameters.Manifest, _registerCornerIcon, _icon32, _iconHover32,
                () => RunIconAction(_iconLeftClick.Value), () => RunIconAction(_iconRightClick.Value),
                rightClickOnRelease: false, _iconLeftClick, _iconRightClick);
            _cornerIcon.ShowKeybind(_openKey);
            _settingsWindow = new SettingsWindow(ModuleName, _icon, "bytex.inventorycleanup.settings");
            AddSettingsTabs();
            var overlayEntries = OverlayEntries().ToArray();
            // By the Allow settings only: a Current Overlay Status, which the bags flip, greys nothing out.
            _displaySettings = new SettingsUsedWhen(() => EnabledOverlays() != Overlays.None, _saveScreenshots, _logOverlayDetails)
                .On(overlayEntries);
            _inventorySettings = new SettingsUsedWhen(() => EnabledOverlays() != Overlays.None, _inventoryKey, _closePause, _interactKey, _heroKey)
                .On(overlayEntries.Append(_showToggle).ToArray());
            foreach (var o in _overlaySettings)
            {
                var allowed = o.Allowed;
                _overlayToggleSettings.Add(new SettingsUsedWhen(() => allowed.Value, o.Dependent().ToArray()).On(allowed));
            }
            GameService.Input.Mouse.LeftMouseButtonPressed += Mouse_LeftPressed;
            GameService.Input.Mouse.LeftMouseButtonReleased += Mouse_LeftReleased;

            _openKey.Value.Enabled = true;
            _openKey.Value.Activated += OpenKey_Activated;
            _searchKey.Value.Enabled = true;
            _searchKey.Value.Activated += SearchKey_Activated;
            _displayKey.Value.Enabled = true;
            _displayKey.Value.Activated += DisplayKey_Activated;
            _inventoryKey.Value.Enabled = true;
            _inventoryKey.Value.BlockSequenceFromGw2 = false; // the game opens its inventory too
            _inventoryKey.Value.Activated += InventoryKey_Activated;
            _interactKey.Value.Enabled = true;
            _interactKey.Value.BlockSequenceFromGw2 = false; // the game interacts too
            _interactKey.Value.Activated += InteractKey_Activated;
            _heroKey.Value.Enabled = true;
            _heroKey.Value.BlockSequenceFromGw2 = false; // the game opens its Hero window too
            _heroKey.Value.Activated += HeroKey_Activated;
            _escapeKey.Enabled = true;
            _escapeKey.Activated += EscapeKey_Activated;
            foreach (var entry in overlayEntries) ((SettingEntry<bool>)entry).SettingChanged += Overlay_SettingChanged;
            _showToggle.SettingChanged += ShowToggle_SettingChanged;
            Loader.ResultChanged += Loader_ResultChanged;
            GameService.Gw2Mumble.PlayerCharacter.NameChanged += Character_NameChanged;
            HookAdviceSettings(true);
            _useWiki.SettingChanged += UseWiki_SettingChanged;
            ModuleParameters.Gw2ApiManager.SubtokenUpdated += Api_SubtokenUpdated;
            // The last session's list first, so the window and its search show something at once; then, as Blish HUD
            // may have given the module its API token before it was listening for it, the account itself.
            _ = StartLoadingAsync();
            if (ShownOverlays() != Overlays.None) _watcher.Scan(WantedKinds());
            return Task.CompletedTask;
        }

        private async Task StartLoadingAsync()
        {
            var loader = Loader;
            await loader.LoadSavedAsync();
            if (ModuleLifetime.Ended) return;
            if (ShownOverlays() != Overlays.None && loader.CanRead) await loader.RefreshAsync();
        }

        protected override void Update(GameTime gameTime)
        {
            LoadQueuedIcons();
            _window?.Update();
            // An advice setting dragged on its slider changes many times a second: worked out again once it settles.
            if (_readviseAt is DateTime due && DateTime.UtcNow >= due)
            {
                _readviseAt = null;
                _ = Loader?.ReadviseAsync();
            }
            // Blish HUD's spinner under the corner icon while the GW2 API is being read, its tooltip saying what for.
            if (_cornerIcon != null) _cornerIcon.LoadingMessage = Loader?.FetchMessage;
        }

        private BgraImage LoadImage(string path)
        {
            using (var stream = ModuleParameters.ContentsManager.GetFileStream(path))
            using (var copy = new MemoryStream())
            {
                stream.CopyTo(copy);
                return IconCache.Decode(copy.ToArray());
            }
        }

        /// <summary>Follows (or stops following) the settings the advice is worked out from.</summary>
        private void HookAdviceSettings(bool on)
        {
            if (on) _priceBasis.SettingChanged += AdviceSetting_Changed;
            else _priceBasis.SettingChanged -= AdviceSetting_Changed;
            foreach (var setting in new[] { _sellThreshold, _extractAbove, _salvageFrom, _salvageYield, _refineAbove, _storageSize })
            {
                if (on) setting.SettingChanged += AdviceSetting_Changed;
                else setting.SettingChanged -= AdviceSetting_Changed;
            }
        }

        private AdviceOptions AdviceOptions() => new AdviceOptions
        {
            InstantSell = _priceBasis.Value == PriceBasis.InstantSell,
            SellThreshold = _sellThreshold.Value * 100,
            ExtractAbove = _extractAbove.Value * 100,
            SalvageYield = _salvageYield.Value,
            SalvageFrom = _salvageFrom.Value * 100,
            RefineAbove = _refineAbove.Value,
            MaterialStorageSize = _storageSize.Value,
            Language = CleanupLoader.LanguageCode(),
        };

        protected override void Unload()
        {
            ModuleLifetime.End(); // stops the watcher and any load still running
            ModuleParameters.Gw2ApiManager.SubtokenUpdated -= Api_SubtokenUpdated;
            _openKey.Value.Enabled = false;
            _openKey.Value.Activated -= OpenKey_Activated;
            _searchKey.Value.Enabled = false;
            _searchKey.Value.Activated -= SearchKey_Activated;
            _displayKey.Value.Enabled = false;
            _displayKey.Value.Activated -= DisplayKey_Activated;
            _inventoryKey.Value.Enabled = false;
            _inventoryKey.Value.Activated -= InventoryKey_Activated;
            _interactKey.Value.Enabled = false;
            _interactKey.Value.Activated -= InteractKey_Activated;
            _heroKey.Value.Enabled = false;
            _heroKey.Value.Activated -= HeroKey_Activated;
            _escapeKey.Enabled = false;
            _escapeKey.Activated -= EscapeKey_Activated;
            GameService.Input.Mouse.LeftMouseButtonPressed -= Mouse_LeftPressed;
            GameService.Input.Mouse.LeftMouseButtonReleased -= Mouse_LeftReleased;
            foreach (var entry in OverlayEntries()) ((SettingEntry<bool>)entry).SettingChanged -= Overlay_SettingChanged;
            _showToggle.SettingChanged -= ShowToggle_SettingChanged;
            if (Loader != null) Loader.ResultChanged -= Loader_ResultChanged;
            GameService.Gw2Mumble.PlayerCharacter.NameChanged -= Character_NameChanged;
            HookAdviceSettings(false);
            _useWiki.SettingChanged -= UseWiki_SettingChanged;
            CursorTooltip.Offset = () => HintBox.CursorOffset;
            _displaySettings?.Dispose();
            _displaySettings = null;
            _inventorySettings?.Dispose();
            _inventorySettings = null;
            foreach (var used in _overlayToggleSettings) used.Dispose();
            _overlayToggleSettings.Clear();
            _window?.Dispose();
            _window = null;
            _overlay?.Dispose();
            _overlay = null;
            if (_refreshButton != null) _refreshButton.Click -= RefreshButton_Click;
            _refreshButton?.Dispose();
            _refreshButton = null;
            if (_toggleButton != null)
            {
                _toggleButton.Click -= ToggleButton_Click;
                _toggleButton.RightMouseButtonReleased -= ToggleButton_RightClick;
            }
            _toggleButton?.Dispose();
            _toggleButton = null;
            _cornerIcon?.Dispose();
            _cornerIcon = null;
            _settingsWindow?.Dispose();
            _settingsWindow = null;
            Overrides?.Flush();
            _savedSearches?.Flush();
            _savedSearches = null;
            Loader?.Dispose();
            Loader = null;
            _iconCache?.Dispose();
            _iconCache = null;
            _icons.Clear();
            _iconQueue.Clear();
            _iconSources.Clear();
            _icon?.Dispose();
            _icon = null;
            _icon32?.Dispose();
            _icon32 = null;
            _iconHover32?.Dispose();
            _iconHover32 = null;
            _refreshArrows?.Dispose();
            _refreshArrows = null;
            _searchIcon?.Dispose();
            _searchIcon = null;
            _savedSearchIcon?.Dispose();
            _savedSearchIcon = null;
            _inventoryIcon?.Dispose();
            _inventoryIcon = null;
            _bagIcon?.Dispose();
            _bagIcon = null;
            _walkthroughIcon?.Dispose();
            _walkthroughIcon = null;
            _sharedSlotsIcon?.Dispose();
            _sharedSlotsIcon = null;
            _bankIcon?.Dispose();
            _bankIcon = null;
            _tradingPostIcon?.Dispose();
            _tradingPostIcon = null;
            lock (_ownIcons)
            {
                foreach (var texture in _ownIcons) texture.Dispose();
                _ownIcons.Clear();
            }
        }

        // ---- ICleanupHost ----

        AsyncTexture2D ICleanupHost.IconOf(int itemId) => IconOf(itemId);

        /// <summary>
        /// An item's icon: a texture that's empty until the icon loads, a few each frame (<see cref="LoadQueuedIcons"/>).
        /// Usually Blish HUD's own texture, shared with every module and not disposed; else the module's (<see cref="DownloadIcon"/>).
        /// </summary>
        private AsyncTexture2D IconOf(int itemId)
        {
            if (_icons.TryGetValue(itemId, out var icon)) return icon;
            var item = Loader?.Current?.Item(itemId);
            int asset = item?.AssetId ?? 0;
            if (asset == 0) return ContentService.Textures.TransparentPixel;
            var shown = new AsyncTexture2D();
            _iconQueue.Enqueue((asset, item.Icon, shown));
            return _icons[itemId] = shown;
        }

        /// <summary>
        /// Starts loading a few queued icons from Blish HUD's asset cache. It gives nothing for an asset newer than its
        /// list of assets (a newer list is only used from its next start), and its error picture, for the rest of the
        /// session, once a download fails after its few retries (hundreds of icons at once can use them up): either way
        /// the module downloads the icon itself.
        /// </summary>
        private void LoadQueuedIcons()
        {
            for (int i = 0; i < IconsPerFrame && _iconQueue.Count > 0; i++)
            {
                var (asset, url, shown) = _iconQueue.Dequeue();
                var source = AsyncTexture2D.FromAssetId(asset);
                if (source == null)
                {
                    DownloadIcon(asset, url, shown, "not in Blish HUD's list of assets");
                    continue;
                }
                _iconSources.Add(source);
                void Take(Texture2D texture)
                {
                    if (texture == ContentService.Textures.Error) DownloadIcon(asset, url, shown, "Blish HUD couldn't download it");
                    else shown.SwapTexture(texture);
                }
                if (source.HasSwapped) Take(source.Texture);
                else source.TextureSwapped += (_, e) => Take(e.NewValue);
            }
        }

        /// <summary>The icon from the module's own icon cache (Blish HUD's saved file, else the render service), off the update thread.</summary>
        private void DownloadIcon(int asset, string url, AsyncTexture2D shown, string why)
        {
            var cache = _iconCache;
            if (ModuleLifetime.Ended || cache == null || string.IsNullOrEmpty(url)) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var (image, source) = await cache.GetAsync(asset, url, ModuleLifetime.Token);
                    var pixels = new Microsoft.Xna.Framework.Color[image.Width * image.Height];
                    var p = image.Pixels;
                    for (int i = 0, j = 0; i < pixels.Length; i++, j += 4)
                    {
                        // BGRA to premultiplied RGBA, as Blish HUD's textures are.
                        int a = p[j + 3];
                        pixels[i] = new Microsoft.Xna.Framework.Color(p[j + 2] * a / 255, p[j + 1] * a / 255, p[j] * a / 255, a);
                    }
                    Texture2D texture;
                    using (var context = GameService.Graphics.LendGraphicsDeviceContext())
                    {
                        texture = new Texture2D(context.GraphicsDevice, image.Width, image.Height);
                        texture.SetData(pixels);
                    }
                    lock (_ownIcons)
                    {
                        // Unload has already disposed the module's icons, so one finished after it would never be.
                        if (ModuleLifetime.Ended)
                        {
                            texture.Dispose();
                            return;
                        }
                        _ownIcons.Add(texture);
                    }
                    shown.SwapTexture(texture);
                    Logger.Debug($"Icon {asset}: {why}; loaded from {source}.");
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    Logger.Debug(ex, $"Icon {asset}: {why}, and the module couldn't get it either.");
                }
            });
        }

        private AsyncTexture2D IconOfKept(int itemId) => Loader?.Current?.Item(itemId) == null ? null : IconOf(itemId);

        string ICleanupHost.WikiPageOf(int itemId) => Loader?.WikiPageOf(itemId);

        void ICleanupHost.OpenSettings() => OpenSettingsWindow();

        MarkerStyle ICleanupHost.WindowMarkerStyle => _windowMarkerStyle.Value;
        int ICleanupHost.IconSize => _iconSize.Value;
        AdviceSet ICleanupHost.SearchHiddenMarks => _searchAdvice.Hidden();
        bool ICleanupHost.SearchShowsAdvice => _searchShowAdvice.Value;

        SavedSearches ICleanupHost.SavedSearches => _savedSearches;
        ExternalLinks ICleanupHost.Links => _links;

        SearchOptions ICleanupHost.SearchOptions => new SearchOptions
        {
            Descriptions = _searchDescriptions.Value,
            EquippedGear = _searchEquipped.Value,
            EquippedBags = _searchBags.Value,
            LegendaryArmory = _searchArmory.Value,
            TradingPost = _searchTradingPost.Value,
        };

        SearchGrouping ICleanupHost.DefaultGrouping => _searchGrouping.Value;
        bool ICleanupHost.FocusSearchOnOpen => _focusSearch.Value;
        int ICleanupHost.RefreshMinutes => _refreshMinutes.Value;

        BagView ICleanupHost.BagView
        {
            get => _bagView.Value;
            set => _bagView.Value = value;
        }

        BankView ICleanupHost.BankView
        {
            get => _bankView.Value;
            set => _bankView.Value = value;
        }

        // ---- Events ----

        private void RunIconAction(IconAction action)
        {
            switch (action)
            {
                case IconAction.OpenWindow:
                    _window.Toggle();
                    break;
                case IconAction.OpenSearch:
                    _window.ToggleSearch();
                    break;
                case IconAction.ToggleDisplayInInventory:
                    ToggleOverlays(_watcher.TrackingAny ? OpenOverlays() : Overlays.All);
                    break;
                case IconAction.OpenSettings:
                    _settingsWindow.Toggle();
                    break;
            }
        }

        /// <summary>
        /// Turns these overlays' markers (only those allowed by their settings) all on or all off: all on turns them off,
        /// all off turns them on, and a mix goes the way most of them are, off if it's half and half. Says which, unless
        /// it's the window's bag button (<paramref name="quiet"/>), which shows it itself.
        /// </summary>
        private void ToggleOverlays(Overlays which, bool quiet = false)
        {
            which &= EnabledOverlays();
            if (which == Overlays.None)
            {
                if (!quiet) Notify.Show(ModuleName, "Every overlay is turned off in the settings.");
                return;
            }
            var shown = ShownOverlays();
            int onCount = OverlayNames.Each.Count(o => (which & o) != 0 && (shown & o) != 0);
            int offCount = OverlayNames.Each.Count(o => (which & o) != 0 && (shown & o) == 0);
            bool on = onCount == 0 || offCount > 0 && onCount > offCount;
            foreach (var o in _overlaySettings)
                if ((which & o.Overlay) != 0) o.On.Value = on;
            if (!quiet) Notify.Show(ModuleName, $"{OverlayNames.List(which)} markers {(on ? "on" : "off")}");
            if (on && Loader.Current == null && !Loader.Loading) _ = Loader.RefreshAsync();
        }

        /// <summary>
        /// The overlays of every window shown now (the vault's and stations' by their tab, once it's known); every
        /// overlay if none is.
        /// </summary>
        private Overlays OpenOverlays()
        {
            var open = _overlay.State?.OpenOverlays ?? Overlays.None;
            if (open != Overlays.None) return open;
            var overlays = Overlays.None;
            foreach (WindowKind kind in Enum.GetValues(typeof(WindowKind)))
                if (_watcher.IsTracking(kind)) overlays |= OverlayNames.Of(kind);
            return overlays == Overlays.None ? Overlays.All : overlays;
        }

        private void OpenKey_Activated(object sender, EventArgs e) => _window.Toggle();

        private void SearchKey_Activated(object sender, EventArgs e) => _window.ToggleSearch();

        /// <summary>
        /// The hotkey turns the markers of every window shown on or off together (a mix goes the way most are, off if
        /// half and half: <see cref="ToggleOverlays"/>); with none shown and every overlay off, it turns them all on. Pressed with markers on but no window shown (the inventory opened at a
        /// vendor, say, which the Inventory Key doesn't see), it looks for the windows again.
        /// </summary>
        private void DisplayKey_Activated(object sender, EventArgs e)
        {
            if (_watcher.TrackingAny)
            {
                ToggleOverlays(OpenOverlays());
                return;
            }
            if (ShownOverlays() == Overlays.None)
            {
                ToggleOverlays(Overlays.All);
                return;
            }
            if (Loader.Current == null && !Loader.Loading) _ = Loader.RefreshAsync();
            _watcher.Scan(WantedKinds());
            Notify.Show(ModuleName, "Looking for your inventory, bank, vendor and Hero window.");
        }

        /// <summary>
        /// These windows are closing: their markers and buttons go at once, and each is looked for again after Wait After
        /// Closing a Window, so it isn't found while it fades out, and one that didn't close is found again.
        /// </summary>
        private void WindowsClosing(WindowKinds kinds)
        {
            var closing = WindowKinds.None;
            foreach (WindowKind kind in Enum.GetValues(typeof(WindowKind)))
            {
                var flag = (WindowKinds)(1 << (int)kind);
                if ((kinds & flag) == 0 || !_watcher.IsTracking(kind)) continue;
                _watcher.HideNow(kind);
                closing |= flag;
            }
            if (closing != WindowKinds.None) _watcher.Scan(closing, TimeSpan.FromMilliseconds(_closePause.Value));
        }

        /// <summary>
        /// Looks for the inventory, with Display in Inventory on or off (its toggle button is shown either way, unless
        /// hidden too). Pressed while the inventory is shown, the key closes it (<see cref="WindowsClosing"/>).
        /// </summary>
        private void InventoryKey_Activated(object sender, EventArgs e)
        {
            if ((WantedKinds() & WindowKinds.Inventory) == 0) return;
            if (_watcher.IsTracking(WindowKind.Inventory)) WindowsClosing(WindowKinds.Inventory);
            else _watcher.Scan(WindowKinds.Inventory);
        }

        /// <summary>
        /// Escape closes the game's windows: every shown window counts as closing (<see cref="WindowsClosing"/>), so one
        /// Escape didn't close (it closes the windows one at a time, or the vendor's list only) is found again after the
        /// wait. Not while typing in chat, where Escape only leaves chat.
        /// </summary>
        private void EscapeKey_Activated(object sender, EventArgs e)
        {
            if (GameService.Gw2Mumble.UI.IsTextInputFocused) return;
            WindowsClosing(WindowKinds.All);
        }

        /// <summary>
        /// Looks for the Hero window, with its markers on or off (for its toggle button). Pressed while it's shown, the key
        /// closes it (<see cref="WindowsClosing"/>).
        /// </summary>
        private void HeroKey_Activated(object sender, EventArgs e)
        {
            if ((WantedKinds() & WindowKinds.Hero) == 0) return;
            if (_watcher.IsTracking(WindowKind.Hero)) WindowsClosing(WindowKinds.Hero);
            else _watcher.Scan(WindowKinds.Hero);
        }

        // The window whose close button the left button went down on; null for none.
        private WindowKind? _closePressedOn;

        /// <summary>The window whose close button (as last found) the cursor is on; null for none.</summary>
        private WindowKind? CloseButtonUnderCursor()
        {
            var state = _overlay?.State;
            if (state == null) return null;
            var mouse = Microsoft.Xna.Framework.Input.Mouse.GetState();
            foreach (var (kind, close) in state.CloseButtons)
            {
                // A pixel or two round it: the picture it was found in is a moment old.
                var near = close;
                near.Inflate(2, 2);
                if (near.Contains(mouse.X, mouse.Y)) return kind;
            }
            return null;
        }

        private void Mouse_LeftPressed(object sender, Blish_HUD.Input.MouseEventArgs e) => _closePressedOn = CloseButtonUnderCursor();

        /// <summary>
        /// A click on a window's close button (pressed and let go on it, as the game takes it) closes it, as its key
        /// does (<see cref="WindowsClosing"/>).
        /// </summary>
        private void Mouse_LeftReleased(object sender, Blish_HUD.Input.MouseEventArgs e)
        {
            var pressed = _closePressedOn;
            _closePressedOn = null;
            if (pressed is WindowKind kind && CloseButtonUnderCursor() == kind) WindowsClosing((WindowKinds)(1 << (int)kind));
        }

        /// <summary>
        /// Looks for the Account Vault, crafting stations and vendors, which open on talking to a banker or vendor or using a station.
        /// Pressed again while one is shown, it's looked for again too: it may have closed, or another opened. Not in
        /// combat, where neither can be used and the key is pressed a lot (looting).
        /// </summary>
        private void InteractKey_Activated(object sender, EventArgs e)
        {
            var kinds = WindowKinds.Interact & WantedKinds();
            if (kinds != WindowKinds.None && !GameService.Gw2Mumble.PlayerCharacter.IsInCombat) _watcher.Scan(kinds);
        }

        /// <summary>
        /// An overlay allowed or not, or turned on or off: looks again, so its markers come at once if its window's open;
        /// off, they go and the buttons stay (unless it isn't allowed: then its window isn't followed).
        /// </summary>
        private void Overlay_SettingChanged(object sender, ValueChangedEventArgs<bool> e) => _watcher.Scan(WantedKinds());

        /// <summary>Looks again, so the button comes at once if the inventory's open (or, with the display off too, it stops looking).</summary>
        private void ShowToggle_SettingChanged(object sender, ValueChangedEventArgs<bool> e) => _watcher.Scan(WindowKinds.All);

        private void ToggleButton_Click(object sender, Blish_HUD.Input.MouseEventArgs e) => ToggleOverlays(ButtonOverlays(), quiet: true);

        /// <summary>
        /// Right-clicking a window's bag opens the Inventory Cleanup window at what that window shows: the bank or
        /// material storage in the Account Vault or at a crafting station (by its tab), else this character's bags.
        /// </summary>
        private void ToggleButton_RightClick(object sender, Blish_HUD.Input.MouseEventArgs e)
        {
            var state = _overlay?.State;
            if (state?.ButtonsFor is WindowKind kind && (kind == WindowKind.AccountVault || kind == WindowKind.Workstation))
            {
                bool materials = (state.ButtonOverlays & (Overlays.Bank | Overlays.MaterialStorage)) == Overlays.MaterialStorage;
                _window.OpenAt(materials ? PlaceKind.Materials : PlaceKind.Bank, null);
                return;
            }
            _window.OpenAt(PlaceKind.Character, GameService.Gw2Mumble.PlayerCharacter.Name);
        }

        private void Loader_ResultChanged()
        {
            if (ShownOverlays() != Overlays.None && Loader?.Current?.HasAdvice == true) _watcher.DataArrived();
        }

        /// <summary>Another character: its items' icons start loading now, before its inventory is opened.</summary>
        private void Character_NameChanged(object sender, ValueEventArgs<string> e) => _watcher?.Prepare();

        private void RefreshButton_Click(object sender, Blish_HUD.Input.MouseEventArgs e)
        {
            string name = GameService.Gw2Mumble.PlayerCharacter.Name;
            // A load already running would do nothing with it: its arrows turn and its tooltip says what it's doing.
            if (Loader == null || Loader.Loading) return;
            // In the Account Vault or at a crafting station, the bank and material storage are shown too.
            if (_overlay.State?.ButtonsFor is WindowKind kind && (kind == WindowKind.AccountVault || kind == WindowKind.Workstation))
            {
                _watcher.VaultRefreshed();
                _ = Loader.RefreshVaultAsync(name);
                return;
            }
            if (string.IsNullOrEmpty(name)) return;
            _watcher.CharacterRefreshed();
            _ = Loader.RefreshCharacterAsync(name);
        }

        private void AdviceSetting_Changed(object sender, EventArgs e) => _readviseAt = DateTime.UtcNow + ReadviseDelay;

        private void UseWiki_SettingChanged(object sender, ValueChangedEventArgs<bool> e)
        {
            // After a load already running, which may have read the setting before it changed.
            if (Loader.Current != null) _ = Loader.RefreshAsync(wait: true);
        }

        private void Api_SubtokenUpdated(object sender, ValueEventArgs<IEnumerable<TokenPermission>> e) =>
            GameService.Overlay.QueueMainThreadUpdate(gameTime =>
            {
                if (ModuleLifetime.Ended) return;
                // A refresh of only the saved items' advice may still be running (started at character select): the items
                // themselves are read once it's done.
                if (_window.Visible || ShownOverlays() != Overlays.None) _ = Loader.RefreshAsync(wait: Loader.AdviceOnly);
            });

        private void ExportAdvice()
        {
            var result = Loader?.Current;
            if (result == null || !result.HasAdvice)
            {
                Notify.Show(ModuleName, "No advice yet: wait for the list to load.");
                return;
            }

            // The verdicts are read here, on the update thread, where re-advice puts new ones on the same slots.
            var export = AdviceExport.Take(result);
            string path = Path.Combine(_directory, "exports", $"advice {DateTime.Now:yyyy-MM-dd HHmmss}.csv");
            bool stale = result.FromCache && result.AdvisedUtc == null;
            Task.Run(() =>
            {
                try
                {
                    export.Write(path);
                    Logger.Info($"Exported the advice for {export.Count:N0} slots to {path}.");
                    string message = stale
                        ? $"Exported {export.Count:N0} items' saved advice, without prices."
                        : $"Exported the advice for {export.Count:N0} items.";
                    GameService.Overlay.QueueMainThreadUpdate(_ => Notify.Show(ModuleName, message));
                    if (!ModuleLifetime.Ended) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
                }
                catch (Exception ex)
                {
                    Logger.Warn(ex, $"Couldn't export the advice to {path}.");
                    Blocked.Check(ex, path);
                    GameService.Overlay.QueueMainThreadUpdate(_ => Notify.Warning(ModuleName, "Couldn't export the advice."));
                }
            });
        }

        private void OpenScreenshotsFolder()
        {
            string folder = Path.Combine(_directory, "screenshots");
            try
            {
                Directory.CreateDirectory(folder);
                System.Diagnostics.Process.Start(folder);
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't open {folder}.");
                Notify.Warning(ModuleName, "Couldn't open the screenshots folder.");
            }
        }
    }
}
