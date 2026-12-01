using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.IO;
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

namespace Bytex.InventoryCleanup
{
    /// <summary>What clicking the corner icon does.</summary>
    public enum IconAction
    {
        [Description("Open Inventory Cleanup")] OpenWindow,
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

    [Export(typeof(Module))]
    public class InventoryCleanupModule : Module, ICleanupHost
    {
        private static readonly Logger Logger = Logger.GetLogger<InventoryCleanupModule>();
        public const string ModuleName = "Inventory Cleanup";

        private SettingEntry<KeyBinding> _openKey;
        private SettingEntry<bool> _display;
        private SettingEntry<KeyBinding> _displayKey;
        private SettingEntry<MarkerStyle> _markerStyle;
        private SettingEntry<bool> _showLine;
        private SettingEntry<bool> _hideKeep;
        private SettingEntry<bool> _registerCornerIcon;
        private SettingEntry<IconAction> _iconLeftClick;
        private SettingEntry<IconAction> _iconRightClick;
        private SettingEntry<PriceBasis> _priceBasis;
        private SettingEntry<int> _sellThreshold;
        private SettingEntry<int> _extractAbove;
        private SettingEntry<int> _salvageYield;
        private SettingEntry<int> _refineAbove;
        private SettingEntry<int> _storageSize;
        private SettingEntry<bool> _useWiki;
        private SettingEntry<bool> _saveScreenshots;

        private Texture2D _icon;
        private Texture2D _icon32;
        private Texture2D _iconHover32;
        private RegisteredCornerIcon _cornerIcon;
        private SettingsWindow _settingsWindow;
        private SettingsUsedWhen _displaySettings;
        private CleanupWindow _window;
        private InventoryOverlay _overlay;
        private InventoryWatcher _watcher;
        private IconCache _iconCache;
        private string _directory;
        private readonly Dictionary<int, AsyncTexture2D> _icons = new Dictionary<int, AsyncTexture2D>();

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
            _display = settings.DefineSetting("DisplayInInventory", false,
                () => "Display in Inventory",
                () => "Colour the slots of the game's own inventory by what to do with each item, while it's open. Works with bags shown or hidden, and while scrolled.");
            _displayKey = settings.DefineSetting("DisplayKey", new KeyBinding(),
                () => "Toggle Display in Inventory Hotkey",
                () => "Turns Display in Inventory on or off.");
            _markerStyle = settings.DefineSetting("MarkerStyle", MarkerStyle.Border,
                () => "Marker Style",
                () => "Border: a frame round the slot in the advice's colour. Corner: a square in the slot's bottom left corner. Tint: the whole slot shaded.");
            _showLine = settings.DefineSetting("ShowAdviceLine", true,
                () => "Show Advice by the Cursor",
                () => "While the cursor is over a marked slot, show what to do with the item and why, left of the cursor, clear of the game's own tooltip.");
            _hideKeep = settings.DefineSetting("HideKeepMarkers", true,
                () => "Hide Markers for Keep",
                () => "Mark only the items to do something with. Off: items to keep get a faint white frame too.");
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
                () => "Advise the Trading Post only for items that bring at least this much each, after fees. Cheaper ones are better sold to a merchant or salvaged.",
                0, 100);
            _extractAbove = settings.DefineSlider("ExtractAboveSilver", 50,
                () => "Extract Upgrades From (Silver)",
                () => "Advise taking the runes, sigils and infusions out of gear first when together they sell for at least this much, after fees.",
                1, 1000);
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
                () => "How many of each material your material storage holds. Auto: worked out from the most you have of any one material, as the API doesn't say.",
                0, 3000);
            _useWiki = settings.DefineSetting("UseWiki", true,
                () => "Use the Wiki's Data",
                () => "Also ask the official wiki about your items: what salvaging gives, festivals, what can't be got again, Mystic Forge recipes that use them, and what's in containers. Off: advice from the GW2 API alone.");
            _saveScreenshots = settings.DefineSetting("SaveInventoryScreenshots", false,
                () => "Save Inventory Screenshots",
                () => "While Display in Inventory is on, save a picture of the inventory every few seconds with the slots it found framed, in the module's screenshots folder (the last 10). For reporting slots that are marked wrongly.");
        }

        public override IView GetSettingsView() => new OpenSettingsView(OpenSettingsWindow);

        /// <summary>The settings window's tabs. A new setting must be added to one, or it won't appear.</summary>
        private void AddSettingsTabs()
        {
            _settingsWindow.AddTab("General", SettingsWindow.Icons.General, () => new SettingsWithValuesView(
                new SettingsSection("Inventory Cleanup Window", new SettingEntry[] { _openKey },
                    ("Open Inventory Cleanup", "Open the window with every character's bags, the bank and the material storage.", () => _window?.Open())),
                new SettingsSection("Display in Inventory", new SettingEntry[] { _display, _displayKey, _markerStyle, _showLine, _hideKeep }),
                new SettingsSection("Corner Icon", new SettingEntry[] { _registerCornerIcon, _iconLeftClick, _iconRightClick })));
            _settingsWindow.AddTab("Advice", SettingsWindow.Icons.List, () =>
            {
                var view = new SettingsWithValuesView(
                    new SettingsSection("Prices", new SettingEntry[] { _priceBasis, _sellThreshold, _extractAbove }),
                    new SettingsSection("Salvaging, Refining and Storage", new SettingEntry[] { _salvageYield, _refineAbove, _storageSize }),
                    new SettingsSection("Data", new SettingEntry[] { _useWiki }));
                view.NamedValues[_storageSize] = new Dictionary<int, string> { [0] = "Auto" };
                return view;
            });
            _settingsWindow.AddTab("Kept Items", SettingsWindow.Icons.Chest, () => new SettingsWithValuesView(
                new SettingsSection("Kept Items", new SettingEntry[0])
                {
                    BuildExtra = panel => KeptItemsList.Build(panel, Overrides, IconOfKept),
                }));
            _settingsWindow.AddTab("Advanced", SettingsWindow.Icons.Wrench, () => new SettingsWithValuesView(
                new SettingsSection("Advanced", new SettingEntry[] { _saveScreenshots },
                    ("Open Screenshots Folder", "Open the folder Save Inventory Screenshots saves to.", OpenScreenshotsFolder))));
            _settingsWindow.AddTab("Information and Help", SettingsWindow.Icons.Info, () => new ModuleInfoView());
            _settingsWindow.AddTab("Updates", SettingsWindow.Icons.Updates, () => new ModuleUpdatesView());
        }

        private void OpenSettingsWindow() => _settingsWindow?.Open(); // null until loaded

        protected override Task LoadAsync()
        {
            ModuleLifetime.Begin();
            _directory = ModuleParameters.DirectoriesManager.GetFullDirectoryPath("inventorycleanup");

            _icon = ModuleParameters.ContentsManager.GetTexture(@"textures\InventoryCleanup.png");
            _icon32 = ModuleParameters.ContentsManager.GetTexture(@"textures\InventoryCleanup-32.png");
            _iconHover32 = ModuleParameters.ContentsManager.GetTexture(@"textures\InventoryCleanupHover-32.png");

            Overrides = new Overrides(_directory);
            Loader = new CleanupLoader(ModuleParameters.Gw2ApiManager, _directory, ModuleParameters.Manifest.Version.ToString(), Overrides,
                AdviceOptions, () => _useWiki.Value);
            _iconCache = new IconCache(_directory);
            _window = new CleanupWindow(this, _icon);

            _overlay = new InventoryOverlay(() => _markerStyle.Value, () => _showLine.Value, () => _hideKeep.Value)
            {
                Parent = GameService.Graphics.SpriteScreen,
            };
            BgraImage emblem;
            using (var stream = ModuleParameters.ContentsManager.GetFileStream(@"textures\InventoryEmblem.png"))
            using (var copy = new MemoryStream())
            {
                stream.CopyTo(copy);
                emblem = IconCache.Decode(copy.ToArray());
            }
            _watcher = new InventoryWatcher(new WatchOptions
            {
                Enabled = () => _display.Value,
                SaveScreenshots = () => _saveScreenshots.Value,
                ScreenshotDirectory = Path.Combine(_directory, "screenshots"),
            }, Loader, _iconCache, emblem, _overlay);
            _watcher.Start();

            _cornerIcon = new RegisteredCornerIcon(ModuleParameters.Manifest, _registerCornerIcon, _icon32, _iconHover32,
                () => RunIconAction(_iconLeftClick.Value), () => RunIconAction(_iconRightClick.Value),
                rightClickOnRelease: false, _iconLeftClick, _iconRightClick);
            _cornerIcon.ShowKeybind(_openKey);
            _settingsWindow = new SettingsWindow(ModuleName, _icon, "bytex.inventorycleanup.settings");
            AddSettingsTabs();
            _displaySettings = new SettingsUsedWhen(() => _display.Value, _markerStyle, _showLine, _hideKeep, _saveScreenshots).On(_display);

            _openKey.Value.Enabled = true;
            _openKey.Value.Activated += OpenKey_Activated;
            _displayKey.Value.Enabled = true;
            _displayKey.Value.Activated += DisplayKey_Activated;
            HookAdviceSettings(true);
            _useWiki.SettingChanged += UseWiki_SettingChanged;
            ModuleParameters.Gw2ApiManager.SubtokenUpdated += Api_SubtokenUpdated;
            // Blish HUD may have given the module its API token before it was listening for it.
            if (_display.Value && Loader.CanRead) _ = Loader.RefreshAsync();
            return Task.CompletedTask;
        }

        /// <summary>Follows (or stops following) the settings the advice is worked out from.</summary>
        private void HookAdviceSettings(bool on)
        {
            if (on) _priceBasis.SettingChanged += AdviceSetting_Changed;
            else _priceBasis.SettingChanged -= AdviceSetting_Changed;
            foreach (var setting in new[] { _sellThreshold, _extractAbove, _salvageYield, _refineAbove, _storageSize })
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
            RefineAbove = _refineAbove.Value,
            MaterialStorageSize = _storageSize.Value,
            Language = GameService.Overlay.UserLocale.Value == Gw2Sharp.WebApi.Locale.English ? "en" : "other",
        };

        protected override void Unload()
        {
            ModuleLifetime.End(); // stops the watcher and any load still running
            ModuleParameters.Gw2ApiManager.SubtokenUpdated -= Api_SubtokenUpdated;
            _openKey.Value.Enabled = false;
            _openKey.Value.Activated -= OpenKey_Activated;
            _displayKey.Value.Enabled = false;
            _displayKey.Value.Activated -= DisplayKey_Activated;
            HookAdviceSettings(false);
            _useWiki.SettingChanged -= UseWiki_SettingChanged;
            _displaySettings?.Dispose();
            _displaySettings = null;
            _window?.Dispose();
            _window = null;
            _overlay?.Dispose();
            _overlay = null;
            _cornerIcon?.Dispose();
            _cornerIcon = null;
            _settingsWindow?.Dispose();
            _settingsWindow = null;
            Overrides?.Flush();
            Loader?.Dispose();
            Loader = null;
            _iconCache?.Dispose();
            _iconCache = null;
            _icons.Clear();
            _icon?.Dispose();
            _icon = null;
            _icon32?.Dispose();
            _icon32 = null;
            _iconHover32?.Dispose();
            _iconHover32 = null;
        }

        // ---- ICleanupHost ----

        AsyncTexture2D ICleanupHost.IconOf(int itemId) => IconOf(itemId);

        private AsyncTexture2D IconOf(int itemId)
        {
            if (_icons.TryGetValue(itemId, out var icon)) return icon;
            int asset = Loader?.Current?.Item(itemId)?.AssetId ?? 0;
            if (asset == 0) return ContentService.Textures.TransparentPixel;
            return _icons[itemId] = AsyncTexture2D.FromAssetId(asset);
        }

        private AsyncTexture2D IconOfKept(int itemId) => Loader?.Current?.Item(itemId) == null ? null : IconOf(itemId);

        string ICleanupHost.WikiPageOf(int itemId) => Loader?.WikiPageOf(itemId);

        void ICleanupHost.OpenSettings() => OpenSettingsWindow();

        // ---- Events ----

        private void RunIconAction(IconAction action)
        {
            switch (action)
            {
                case IconAction.OpenWindow:
                    _window.Toggle();
                    break;
                case IconAction.ToggleDisplayInInventory:
                    ToggleDisplay();
                    break;
                case IconAction.OpenSettings:
                    _settingsWindow.Toggle();
                    break;
            }
        }

        private void ToggleDisplay()
        {
            _display.Value = !_display.Value;
            Notify.Show(ModuleName, _display.Value ? "Display in Inventory on" : "Display in Inventory off");
            if (_display.Value && Loader.Current == null) _ = Loader.RefreshAsync();
        }

        private void OpenKey_Activated(object sender, EventArgs e) => _window.Toggle();

        private void DisplayKey_Activated(object sender, EventArgs e) => ToggleDisplay();

        private void AdviceSetting_Changed(object sender, EventArgs e) => _ = Loader.ReadviseAsync();

        private void UseWiki_SettingChanged(object sender, ValueChangedEventArgs<bool> e)
        {
            if (Loader.Current != null) _ = Loader.RefreshAsync();
        }

        private void Api_SubtokenUpdated(object sender, ValueEventArgs<IEnumerable<TokenPermission>> e) =>
            GameService.Overlay.QueueMainThreadUpdate(gameTime =>
            {
                if (ModuleLifetime.Ended) return;
                if (_window.Visible || _display.Value) _ = Loader.RefreshAsync();
            });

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
