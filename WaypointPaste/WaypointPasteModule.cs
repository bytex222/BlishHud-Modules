using System;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Blish_HUD;
using Blish_HUD.Content;
using Blish_HUD.Controls;
using Blish_HUD.Graphics.UI;
using Blish_HUD.Input;
using Blish_HUD.Modules;
using Blish_HUD.Settings;
using Gw2Sharp.ChatLinks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Bytex.ModuleShared;
using static Bytex.ModuleShared.ChatInput;
using Mouse = Blish_HUD.Controls.Intern.Mouse;

namespace Bytex.WaypointPaste
{
    /// <summary>What clicking the corner icon does.</summary>
    public enum IconAction
    {
        [Description("Open Settings")] OpenSettings,
        [Description("Paste Waypoint")] PasteWaypoint,
        [Description("Paste and Click Waypoint")] PasteAndClickWaypoint,
        [Description("Nothing")] Nothing,
    }

    [Export(typeof(Module))]
    public class WaypointPasteModule : Module
    {
        private static readonly Logger Logger = Logger.GetLogger<WaypointPasteModule>();
        private const string ModuleName = "Waypoint Paste";

        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

        // The desktop across all monitors; a monitor left of or above the main one has negative coordinates.
        private const int SmXVirtualScreen = 76, SmYVirtualScreen = 77, SmCxVirtualScreen = 78, SmCyVirtualScreen = 79;

        private SettingEntry<KeyBinding> _pasteKey;
        private SettingEntry<string> _waypoint;
        private SettingEntry<bool> _useClipboardFirst;
        private SettingEntry<bool> _overwriteUnsentText;
        private SettingEntry<bool> _switchBackToSay;
        private SettingEntry<bool> _autoClickLink;
        private SettingEntry<KeyBinding> _setClickPositionKey;
        private SettingEntry<int> _clickWaitMs;
        private SettingEntry<int> _clickX;
        private SettingEntry<int> _clickY;
        private SettingEntry<bool> _showClickPosition;
        private SettingEntry<int> _keyDelayMs;
        private SettingEntry<int> _openChatDelayMs;
        private SettingEntry<int> _readChatDelayMs;
        private SettingEntry<int> _closeChatDelayMs;
        private SettingEntry<int> _holdClickMs;
        private SettingEntry<bool> _registerCornerIcon;
        private SettingEntry<IconAction> _iconLeftClick;
        private SettingEntry<IconAction> _iconRightClick;

        private bool _busy;
        private SettingsUsedWhen _reopenSettings;

        private Texture2D _icon;
        private Texture2D _icon32; // the corner icon's, drawn at 32 px
        private Texture2D _iconHover32;
        private RegisteredCornerIcon _cornerIcon;
        private SettingsWindow _settingsWindow;

        private ClickMarker _clickMarker;
        // The marker is also shown until then, after the position is set or changed.
        private DateTime _showMarkerUntilUtc;
        private static readonly TimeSpan MarkerShowTime = TimeSpan.FromSeconds(3);

        [ImportingConstructor]
        public WaypointPasteModule([Import("ModuleParameters")] ModuleParameters moduleParameters) : base(moduleParameters) { }

        protected override void DefineSettings(SettingCollection settings)
        {
            // Saved under its old key, so the choice made with Show Corner Icon carries over.
            _registerCornerIcon = settings.DefineSetting("ShowCornerIcon", true,
                () => "Register Corner Icon",
                () => "Whether the module should register a corner icon. Off: paste with Paste Waypoint Hotkey, and open the settings with Settings on the module's page in Blish HUD's settings.");
            _iconLeftClick = settings.DefineSetting("IconLeftClick", IconAction.OpenSettings,
                () => "Corner Icon Left Click Action",
                () => "Defines the action of the corner icon when left clicked. Paste and Click Waypoint clicks the link only when Auto-Click Chat Link is on; otherwise it's the same as Paste Waypoint.");
            _iconRightClick = settings.DefineSetting("IconRightClick", IconAction.PasteAndClickWaypoint,
                () => "Corner Icon Right Click Action",
                () => "Defines the action of the corner icon when right clicked. Paste and Click Waypoint clicks the link only when Auto-Click Chat Link is on; otherwise it's the same as Paste Waypoint.");
            _pasteKey = settings.DefineSetting("PasteKey", new KeyBinding(),
                () => "Paste Waypoint Hotkey",
                () => "Whispers the waypoint to your own character, so its link shows up in chat, ready to click or share.");
            _waypoint = settings.DefineSetting("Waypoint", "[&BCAJAAA=]",
                () => "Waypoint Chat Code",
                () => "The waypoint to paste, for example [&BCAJAAA=]. Shift-click a waypoint on the map to get its code.");
            _useClipboardFirst = settings.DefineSetting("UseClipboardFirst", true,
                () => "Use Copied Waypoint First",
                () => "If your clipboard holds a waypoint, point of interest or vista chat code, paste that instead of the saved one.");
            _overwriteUnsentText = settings.DefineSetting("OverwriteUnsentText", false,
                () => "Overwrite Unsent Chat Text",
                () => "If the chat box still holds text you typed but didn't send, delete it and send the whisper. The deleted text can't be recovered. Off: stop and leave your text in chat.");
            _switchBackToSay = settings.DefineSetting("SwitchBackToSay", false,
                () => "Switch to /s After Whisper",
                () => "After the whisper is sent, switch chat back to /s, so the next message you type isn't also whispered to yourself. With Auto-Click Chat Link, this happens before the link is clicked. Off: chat stays on the whisper channel.");
            _autoClickLink = settings.DefineSetting("AutoClickChatLink", false,
                () => "Auto-Click Chat Link",
                () => "After the whisper is sent, click its link in chat for you. Save the spot to click with Set Click Position Hotkey first.");
            _setClickPositionKey = settings.DefineSetting("SetClickPositionKey", new KeyBinding(),
                () => "Set Click Position Hotkey",
                () => "Send a waypoint whisper, hover over its link in chat, then press this to save that spot. Set it again if you move or resize chat.");
            // 0, 0 means not set: the top-left corner of the main screen is never where a chat link lands.
            int left = GetSystemMetrics(SmXVirtualScreen), top = GetSystemMetrics(SmYVirtualScreen);
            _clickX = settings.DefineSlider("ClickX", 0,
                () => "Click Position X",
                () => "Screen X position of the chat link, in pixels. Set by Set Click Position Hotkey, or type it in. 0, 0 means not set.",
                left, left + GetSystemMetrics(SmCxVirtualScreen) - 1);
            _clickY = settings.DefineSlider("ClickY", 0,
                () => "Click Position Y",
                () => "Screen Y position of the chat link, in pixels. Set by Set Click Position Hotkey, or type it in. 0, 0 means not set.",
                top, top + GetSystemMetrics(SmCyVirtualScreen) - 1);
            _showClickPosition = settings.DefineSetting("ShowClickPosition", false,
                () => "Show Click Position",
                () => "Mark the saved click position on screen, to check it's over the chat link. Off: it's still shown for a few seconds after Set Click Position Hotkey is pressed or the position is changed.");
            _clickWaitMs = settings.DefineSlider("ClickWaitMs", 981,
                () => "Wait Before Clicking (ms)",
                () => "Once the whisper is sent, the cursor moves onto the link's spot and rests there this long, for the whisper to show up in chat and the game to see the cursor over it, before clicking. Raise it if the click happens before the whisper is there.",
                0, 3000);
            _keyDelayMs = settings.DefineSlider("KeyDelayMs", 30,
                () => KeysSettingName + " (ms)",
                () => "How long to wait between simulated key presses while the whisper is typed, and how long Ctrl is held for Ctrl+V, Ctrl+A and Ctrl+C. Raise it if the whisper is sometimes typed wrong or not sent. Below one game frame (about 16 ms at 60 FPS) keys may be missed.",
                0, 250);
            _openChatDelayMs = settings.DefineSlider("OpenChatDelayMs", 20,
                () => "Wait Before Typing (ms)",
                () => "How long to wait after chat opens before anything is typed into it. Raise it if the start of the whisper is sometimes missing.",
                0, 1000);
            _readChatDelayMs = settings.DefineSlider("ReadChatDelayMs", 20,
                () => "Wait Before Checking the Chat Box (ms)",
                () => "How long to wait after the chat box's text is copied before it's checked: first for text you hadn't sent, then that the whisper was typed right. Raise it if you're told the whisper wasn't typed correctly when it looked fine.",
                0, 1000);
            _closeChatDelayMs = settings.DefineSlider("CloseChatDelayMs", 60,
                () => "Wait Before Reopening Chat (ms)",
                () => "How long to wait after the whisper is sent, before chat is opened again to switch back to /s. Used only while Switch to /s After Whisper is on.",
                0, 1000);
            _holdClickMs = settings.DefineSlider("HoldClickMs", 60,
                () => "Hold Click For (ms)",
                () => "How long the mouse button is held down to click the link, and how long to wait after it's let go before your cursor is put back.",
                0, 1000);
        }

        private const string KeysSettingName = "Wait Between Key Presses";

        private ChatDelays Delays => new ChatDelays(_openChatDelayMs.Value, _closeChatDelayMs.Value, _keyDelayMs.Value,
            _readChatDelayMs.Value, KeysSettingName);

        // Blish HUD's settings page only opens the module's own settings window.
        public override IView GetSettingsView() => new OpenSettingsView(OpenSettingsWindow);

        private void AddSettingsTabs()
        {
            _settingsWindow.AddTab("General", SettingsWindow.Icons.General, () => new SettingsWithValuesView(
                new SettingsSection("Pasting", new SettingEntry[] { _pasteKey, _waypoint, _useClipboardFirst }),
                new SettingsSection("Chat", new SettingEntry[] { _overwriteUnsentText, _switchBackToSay }),
                new SettingsSection("Corner Icon", new SettingEntry[] { _registerCornerIcon, _iconLeftClick, _iconRightClick })));
            _settingsWindow.AddTab("Auto-Click", SettingsWindow.Icons.Mouse, () => new SettingsWithValuesView(
                new SettingsSection("Auto-Click", new SettingEntry[] { _autoClickLink }),
                new SettingsSection("Click Position", new SettingEntry[] { _setClickPositionKey, _clickX, _clickY, _showClickPosition })));
            // Every wait, in the order the steps happen.
            _settingsWindow.AddTab("Timing", SettingsWindow.Icons.Hourglass, () => new SettingsWithValuesView(
                new SettingsSection("Whisper", new SettingEntry[] { _openChatDelayMs, _keyDelayMs, _readChatDelayMs, _closeChatDelayMs }),
                new SettingsSection("Auto-Click", new SettingEntry[] { _clickWaitMs, _holdClickMs })));
            _settingsWindow.AddTab("Information and Help", SettingsWindow.Icons.Info, () => new ModuleInfoView());
            _settingsWindow.AddTab("Updates", SettingsWindow.Icons.Updates, () => new ModuleUpdatesView());
        }

        private void OpenSettingsWindow() => _settingsWindow?.Open(); // null until loaded

        // Textures are loaded here rather than in Initialize, as Blish HUD's module guide asks.
        protected override Task LoadAsync()
        {
            _icon = ModuleParameters.ContentsManager.GetTexture(@"textures\WaypointPaste.png");
            _icon32 = ModuleParameters.ContentsManager.GetTexture(@"textures\WaypointPaste-32.png");
            _iconHover32 = ModuleParameters.ContentsManager.GetTexture(@"textures\WaypointPasteHover-32.png");
            // Right-click on release, not press: the button mustn't still be held while keys are typed and the link is clicked.
            _cornerIcon = new RegisteredCornerIcon(ModuleParameters.Manifest, _registerCornerIcon, _icon32, _iconHover32,
                () => RunIconAction(_iconLeftClick.Value), () => RunIconAction(_iconRightClick.Value),
                rightClickOnRelease: true, _iconLeftClick, _iconRightClick);
            _cornerIcon.ShowKeybind(_pasteKey);
            // The same window as the other modules' settings, so they look alike.
            _settingsWindow = new SettingsWindow("Waypoint Paste", _icon, "bytex.waypointpaste.settings");
            AddSettingsTabs();
            return Task.CompletedTask;
        }

        private void RunIconAction(IconAction action)
        {
            switch (action)
            {
                case IconAction.OpenSettings:
                    _settingsWindow.Toggle();
                    break;
                case IconAction.PasteWaypoint:
                    StartPaste(click: false, fromIcon: true);
                    break;
                case IconAction.PasteAndClickWaypoint:
                    StartPaste(click: _autoClickLink.Value, fromIcon: true);
                    break;
            }
        }

        protected override void Initialize()
        {
            ModuleLifetime.Begin();
            _pasteKey.Value.Enabled = true;
            _pasteKey.Value.Activated += PasteKey_Activated;
            _setClickPositionKey.Value.Enabled = true;
            _setClickPositionKey.Value.Activated += SetClickPositionKey_Activated;
            _clickX.SettingChanged += ClickPosition_SettingChanged;
            _clickY.SettingChanged += ClickPosition_SettingChanged;
            // Chat is only reopened to switch back to /s: a paste never starts with chat open.
            _reopenSettings = new SettingsUsedWhen(() => _switchBackToSay.Value, _closeChatDelayMs).On(_switchBackToSay);

            _clickMarker = new ClickMarker { Parent = GameService.Graphics.SpriteScreen, Visible = false };
        }

        protected override void Update(GameTime gameTime)
        {
            Point position = default;
            bool show = (_showClickPosition.Value || DateTime.UtcNow < _showMarkerUntilUtc)
                && !(_clickX.Value == 0 && _clickY.Value == 0)
                && GameService.GameIntegration.Gw2Instance.IsInGame
                && TryScreenToUi(_clickX.Value, _clickY.Value, out position);
            if (show) _clickMarker.CenterAt(position);
            _clickMarker.Visible = show;
        }

        /// <summary>A screen position in Blish HUD's UI units, which start at GW2's client area and scale with UI Size.</summary>
        private static bool TryScreenToUi(int x, int y, out Point position)
        {
            position = default;
            if (!Gw2Window.TryGetClientArea(out var client)) return false;
            float scale = GameService.Graphics.UIScaleMultiplier;
            position = new Point((int)Math.Round((x - client.X) / scale), (int)Math.Round((y - client.Y) / scale));
            return true;
        }

        private void ClickPosition_SettingChanged(object sender, ValueChangedEventArgs<int> e) =>
            _showMarkerUntilUtc = DateTime.UtcNow + MarkerShowTime;

        protected override void Unload()
        {
            ModuleLifetime.End(); // stops any key sequence or download still running
            _pasteKey.Value.Enabled = false;
            _pasteKey.Value.Activated -= PasteKey_Activated;
            _setClickPositionKey.Value.Enabled = false;
            _setClickPositionKey.Value.Activated -= SetClickPositionKey_Activated;
            _clickX.SettingChanged -= ClickPosition_SettingChanged;
            _clickY.SettingChanged -= ClickPosition_SettingChanged;
            _reopenSettings?.Dispose();
            _reopenSettings = null;
            _clickMarker?.Dispose();
            _clickMarker = null;
            _cornerIcon?.Dispose();
            _cornerIcon = null;
            _settingsWindow?.Dispose();
            _settingsWindow = null;
            _icon?.Dispose();
            _icon = null;
            _icon32?.Dispose();
            _iconHover32?.Dispose();
            _icon32 = null;
            _iconHover32 = null;
        }

        private void SetClickPositionKey_Activated(object sender, EventArgs e)
        {
            var cursor = Mouse.GetPosition();
            _clickX.Value = cursor.X;
            _clickY.Value = cursor.Y;
            _showMarkerUntilUtc = DateTime.UtcNow + MarkerShowTime; // even if the position didn't change
            Notify.Show(ModuleName, "Chat link click position saved.");
        }

        private void PasteKey_Activated(object sender, EventArgs e) => StartPaste(_autoClickLink.Value, fromIcon: false);

        /// <summary>
        /// Whispers the waypoint, then clicks its link if <paramref name="click"/>. A hotkey only works while the game
        /// has focus; after clicking the icon Blish HUD may have it, so the game is focused first.
        /// </summary>
        private void StartPaste(bool click, bool fromIcon)
        {
            var gw2 = GameService.GameIntegration.Gw2Instance;
            if (_busy) return;
            if (!fromIcon && (!gw2.IsInGame || !gw2.Gw2HasFocus)) return;
            if (fromIcon && !gw2.IsInGame)
            {
                Notify.Warning(ModuleName, "You need to be in game first.");
                return;
            }

            if (GameService.Gw2Mumble.UI.IsMapOpen)
            {
                Notify.Warning(ModuleName, MapOpenMessage);
                return;
            }

            // Chat must start closed: typing into an open message would mix with the whisper.
            if (GameService.Gw2Mumble.UI.IsTextInputFocused)
            {
                Notify.Warning(ModuleName, "Close chat first.");
                return;
            }

            // Set here, not in the task, so a second press can't start another paste before it runs.
            _busy = true;
            // Off Blish HUD's input thread: awaits would resume there, and if Blish HUD restarts that thread
            // the paste never finishes and _busy stays set until reload.
            _ = Task.Run(() => PasteWaypointAsync(click, focusGame: fromIcon));
        }

        private async Task PasteWaypointAsync(bool click, bool focusGame)
        {
            // The whisper is typed through the clipboard, so it's always put back afterwards. Even an empty
            // clipboard is restored, so the message typed last isn't left behind.
            SavedClipboard saved = null;
            try
            {
                ChatDelays delays = Delays;
                saved = await SavedClipboard.SaveAsync();
                string clipboard = saved.Text;

                string waypoint = _useClipboardFirst.Value && IsPointOfInterest(clipboard) ? clipboard.Trim() : _waypoint.Value.Trim();
                if (!IsPointOfInterest(waypoint)) throw new AbortException("The saved waypoint isn't a valid chat code. Check Waypoint Chat Code in the settings.");

                if (focusGame) await ChatActions.FocusGameAsync();

                // Switching back to /s is part of the whisper, so it always happens before the link is clicked.
                await ChatActions.WhisperToSelfAsync(waypoint, delays, _overwriteUnsentText.Value, _switchBackToSay.Value);

                if (click) await ClickChatLinkAsync(delays);
            }
            catch (AbortException ex)
            {
                Notify.Warning(ModuleName, ex.Message);
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Waypoint Paste failed.");
                Notify.Warning(ModuleName, "Failed. See the Blish HUD log for details.");
            }
            finally
            {
                if (saved != null) await saved.RestoreAsync();
                _busy = false;
            }
        }

        private async Task ClickChatLinkAsync(ChatDelays delays)
        {
            if (_clickX.Value == 0 && _clickY.Value == 0)
                throw new AbortException("Whisper sent, but no click position is saved. Hover over the link in chat and press Set Click Position Hotkey.");

            EnsureSafe(chatOpen: false);

            // Real input at the link, as GW2 needs the cursor over it; the player gets their cursor back afterwards.
            // The cursor rests there while the whisper comes back from the server and shows up in chat.
            await ClickAtAsync(_clickX.Value, _clickY.Value, _clickWaitMs.Value, _holdClickMs.Value, async () =>
            {
                // Chat may be open again by now (an empty box); a click with it open goes to chat, not the link.
                await ChatActions.CloseEmptyChatAsync(delays, "Chat has text in it, so the link wasn't clicked.", "before clicking the link");
                EnsureSafe(chatOpen: false);
                return true;
            });
        }

        /// <summary>Waypoints, points of interest and vistas all share the PointOfInterest link type.</summary>
        private static bool IsPointOfInterest(string text) =>
            !string.IsNullOrWhiteSpace(text)
            && Gw2ChatLink.TryParse(text.Trim(), out IGw2ChatLink link)
            && link?.Type == ChatLinkType.PointOfInterest;

    }
}
