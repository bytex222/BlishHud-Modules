using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Blish_HUD;
using Blish_HUD.Controls.Extern;
using Blish_HUD.Input;
using Microsoft.Xna.Framework.Input;
using Keyboard = Blish_HUD.Controls.Intern.Keyboard;
using Mouse = Blish_HUD.Controls.Intern.Mouse;
using MouseButton = Blish_HUD.Controls.Intern.MouseButton;

namespace Bytex.ModuleShared
{
    /// <summary>Stops a simulated input sequence; the message is shown to the player.</summary>
    internal sealed class AbortException : Exception
    {
        public AbortException(string message) : base(message) { }
    }

    /// <summary>
    /// Simulated typing into GW2 chat. Keys are sent system-wide, so every key first checks that GW2 still has focus
    /// (they'd go to another app), that the map is closed (chat can't be used over it) and that chat is open or closed
    /// as expected (otherwise V, Tab and Enter act as game keys).
    /// </summary>
    internal static class ChatInput
    {
        public static bool IsSafe(bool chatOpen)
        {
            var gw2 = GameService.GameIntegration.Gw2Instance;
            var ui = GameService.Gw2Mumble.UI;
            return !ModuleLifetime.Ended && gw2.IsInGame && gw2.Gw2HasFocus && !ui.IsMapOpen && ui.IsTextInputFocused == chatOpen;
        }

        /// <summary>
        /// <see cref="EnsureSafe"/> for keys meant for chat: chat can't be used while the world map is open, so they'd
        /// act on the map instead.
        /// </summary>
        public static void EnsureChatUsable(bool chatOpen)
        {
            EnsureSafe(chatOpen);
            if (GameService.Gw2Mumble.UI.IsMapOpen) throw new AbortException(MapOpenMessage);
        }

        /// <summary>Shown when a chat action is stopped or refused because the map is open.</summary>
        public const string MapOpenMessage = "Chat can't be used while the map is open.";

        public static void EnsureSafe(bool chatOpen)
        {
            ModuleLifetime.ThrowIfEnded(); // nothing more is sent once the module is turned off
            var gw2 = GameService.GameIntegration.Gw2Instance;
            if (!gw2.Gw2HasFocus) throw new AbortException("Stopped because Guild Wars 2 lost focus.");
            if (!gw2.IsInGame) throw new AbortException("Stopped because you left the game (loading screen?).");
            if (GameService.Gw2Mumble.UI.IsTextInputFocused != chatOpen)
                throw new AbortException(chatOpen ? "Stopped because chat closed." : "Close chat first.");
        }

        /// <summary>
        /// Shift is lifted right before the key: the player may still be holding it (Home would become "select to start"),
        /// and key repeat would press it again if it were lifted any earlier.
        /// </summary>
        public static void Stroke(VirtualKeyShort key, bool chatOpen = true)
        {
            EnsureChatUsable(chatOpen);
            Keyboard.Release(VirtualKeyShort.LSHIFT, true);
            Keyboard.Release(VirtualKeyShort.RSHIFT, true);
            Keyboard.Stroke(key, true);
        }

        /// <summary>GW2 reads keys once per frame, so Ctrl must be held for a moment before the key counts as a shortcut.</summary>
        public static async Task CtrlStrokeAsync(VirtualKeyShort key, int delay)
        {
            EnsureChatUsable(chatOpen: true);
            Keyboard.Press(VirtualKeyShort.LCONTROL, true);
            try
            {
                await Task.Delay(delay);
                Stroke(key);
                await Task.Delay(delay);
            }
            finally
            {
                // Never leave a simulated Ctrl held down system-wide.
                Keyboard.Release(VirtualKeyShort.LCONTROL, true);
            }
            await Task.Delay(delay);
        }

        public static async Task SetClipboardAsync(string text)
        {
            if (await ClipboardUtil.WindowsClipboardService.SetTextAsync(text)) return;

            // Another program may be holding the clipboard open.
            throw new AbortException("Couldn't use the clipboard. Another program may be using it; try again.");
        }

        public static async Task<bool> WaitAsync(Func<bool> condition, int timeoutMs)
        {
            for (int waited = 0; waited < timeoutMs; waited += 10)
            {
                if (condition()) return true;
                await Task.Delay(10);
            }
            return false;
        }

        /// <summary>
        /// Blish HUD's Mouse.RotateWheel takes the distance modulo a notch (120), so a whole notch would send nothing:
        /// this is the most one call can send. Send it once for each notch.
        /// </summary>
        public const int WheelNotch = 119;

        /// <summary>
        /// Whether Shift is held, as Blish HUD saw it this frame. It's one value, so it can be read from any thread,
        /// unlike walking Blish HUD's list of keys down while the update thread changes it.
        /// </summary>
        public static bool IsShiftDown() => GameService.Input.Keyboard.ActiveModifiers.HasFlag(ModifierKeys.Shift);

        /// <summary>Whether Shift, Ctrl or Alt is held, as <see cref="IsShiftDown"/>.</summary>
        public static bool ModifiersDown() => GameService.Input.Keyboard.ActiveModifiers != ModifierKeys.None;

        /// <summary>
        /// Waits for the player to let go of Shift, Ctrl and Alt, which would turn the keys and clicks that follow into
        /// other shortcuts (a hotkey's own modifiers are often still held). With <paramref name="sendRelease"/>, releases
        /// are sent for them first, in case a simulated one was left down.
        /// </summary>
        /// <param name="message">Shown if they're still held after 2 seconds.</param>
        public static async Task WaitForModifiersReleasedAsync(string message, bool sendRelease)
        {
            if (sendRelease)
            {
                foreach (var key in new[] { VirtualKeyShort.LSHIFT, VirtualKeyShort.RSHIFT, VirtualKeyShort.LCONTROL,
                             VirtualKeyShort.RCONTROL, VirtualKeyShort.LMENU, VirtualKeyShort.RMENU })
                    Keyboard.Release(key, true);
            }
            if (!await WaitAsync(() => !ModifiersDown(), 2000)) throw new AbortException(message);
        }

        /// <summary>
        /// Presses one of the game's key bindings: its modifiers, then (after a moment, as GW2 reads keys once per frame
        /// and must see them held) its key. The modifiers are always let go again. Chat must be closed.
        /// </summary>
        /// <param name="unsetMessage">The <see cref="AbortException"/> message if the binding has no key.</param>
        /// <param name="check">Also called before each key, with <see cref="EnsureSafe"/>; throws to stop.</param>
        public static async Task PressBindingAsync(KeyBinding binding, int delay, string unsetMessage, Action check = null)
        {
            if (binding == null || binding.PrimaryKey == Keys.None) throw new AbortException(unsetMessage);

            var modifiers = new List<VirtualKeyShort>();
            if (binding.ModifierKeys.HasFlag(ModifierKeys.Ctrl)) modifiers.Add(VirtualKeyShort.LCONTROL);
            if (binding.ModifierKeys.HasFlag(ModifierKeys.Alt)) modifiers.Add(VirtualKeyShort.LMENU);
            if (binding.ModifierKeys.HasFlag(ModifierKeys.Shift)) modifiers.Add(VirtualKeyShort.LSHIFT);

            check?.Invoke();
            EnsureSafe(chatOpen: false);
            try
            {
                foreach (var key in modifiers) Keyboard.Press(key, true);
                if (modifiers.Count > 0)
                {
                    await Task.Delay(delay);
                    check?.Invoke();
                    EnsureSafe(chatOpen: false);
                }
                // XNA key codes are Windows virtual-key codes.
                Keyboard.Stroke((VirtualKeyShort)binding.PrimaryKey, true);
                if (modifiers.Count > 0) await Task.Delay(delay); // held until GW2 has read the key with them
            }
            finally
            {
                // Never leave a simulated modifier held down system-wide.
                foreach (var key in modifiers) Keyboard.Release(key, true);
            }
        }

        /// <summary>
        /// Clicks the left button at a screen position (real input, as GW2 needs the cursor there), then puts the cursor
        /// back where the player had it. <paramref name="beforePress"/> is asked right before the button goes down; if it
        /// returns false, nothing is clicked. The button is never left held down.
        /// </summary>
        /// <returns>Whether it clicked.</returns>
        public static Task<bool> ClickAtAsync(int x, int y, int delay, Func<bool> beforePress) =>
            ClickAtAsync(x, y, delay, delay, beforePress);

        /// <summary>
        /// <see cref="ClickAtAsync(int, int, int, Func{bool})"/> with its own waits: <paramref name="moveDelay"/> after the
        /// cursor is moved there, before the press; <paramref name="holdDelay"/> with the button held, and again after it
        /// is let go, before the cursor goes back.
        /// </summary>
        public static Task<bool> ClickAtAsync(int x, int y, int moveDelay, int holdDelay, Func<bool> beforePress) =>
            ClickAtAsync(x, y, moveDelay, holdDelay, () => Task.FromResult(beforePress()));

        /// <summary>
        /// <see cref="ClickAtAsync(int, int, int, int, Func{bool})"/> whose check before the press can send keys or wait
        /// (the cursor stays on the spot meanwhile).
        /// </summary>
        public static async Task<bool> ClickAtAsync(int x, int y, int moveDelay, int holdDelay, Func<Task<bool>> beforePress)
        {
            var previous = Mouse.GetPosition();
            bool buttonDown = false;
            try
            {
                // sendToSystem: screen coordinates, and real input rather than window messages.
                Mouse.SetPosition(x, y, true);
                await Task.Delay(moveDelay); // let GW2 see the cursor there before clicking
                if (!await beforePress()) return false;
                Mouse.Press(MouseButton.LEFT, sendToSystem: true);
                buttonDown = true;
                await Task.Delay(holdDelay); // GW2 reads input once per frame
                Mouse.Release(MouseButton.LEFT, sendToSystem: true);
                buttonDown = false;
                await Task.Delay(holdDelay);
                return true;
            }
            finally
            {
                if (buttonDown) Mouse.Release(MouseButton.LEFT, sendToSystem: true);
                Mouse.SetPosition(previous.X, previous.Y, true);
            }
        }
    }
}
