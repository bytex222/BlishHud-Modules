using System.Threading.Tasks;
using Blish_HUD;
using Blish_HUD.Controls.Extern;
using static Bytex.ModuleShared.ChatInput;
using Keyboard = Blish_HUD.Controls.Intern.Keyboard;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// How long chat actions wait after each kind of step, in ms. A plain number converts to the same wait for every step.
    /// </summary>
    internal readonly struct ChatDelays
    {
        /// <summary>After chat opens, before typing into it.</summary>
        public int OpenChat { get; }
        /// <summary>After chat closes, before it's opened again (chat open at the start, switching back to /s).</summary>
        public int CloseChat { get; }
        /// <summary>Between typed keys, and how long Ctrl is held around a shortcut.</summary>
        public int Keys { get; }
        /// <summary>After copying the chat box, before reading the clipboard.</summary>
        public int Copy { get; }
        /// <summary>The label of the module's setting for <see cref="Keys"/>, named in messages that suggest raising it.</summary>
        public string KeysSetting => _keysSetting ?? "Key Press Delay";
        private readonly string _keysSetting;

        public ChatDelays(int openChat, int closeChat, int keys, int copy, string keysSetting = null)
        {
            _keysSetting = keysSetting;
            OpenChat = openChat;
            CloseChat = closeChat;
            Keys = keys;
            Copy = copy;
        }

        public static implicit operator ChatDelays(int delay) => new ChatDelays(delay, delay, delay, delay);
    }

    /// <summary>
    /// Whole chat actions built from <see cref="ChatInput"/>. They use the clipboard and leave whatever they put there;
    /// callers save and restore it.
    /// </summary>
    internal static class ChatActions
    {
        private static readonly Logger Log = Logger.GetLogger(typeof(ChatActions));

        // Put on the clipboard before copying the chat box; still there afterwards means the box was empty.
        private const string DraftCheckMarker = "Bytex.ModuleShared:empty-chat-check";

        /// <summary>A Blish HUD text box takes keyboard focus from GW2; simulated keys must go to the game.</summary>
        public static async Task FocusGameAsync()
        {
            var gw2 = GameService.GameIntegration.Gw2Instance;
            if (!gw2.IsInGame) throw new AbortException("You need to be in game first, not on a loading screen or character select.");
            // Windows can refuse or undo a focus switch, so ask again until GW2 has kept focus for a few frames.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ModuleLifetime.ThrowIfEnded();
                if (!gw2.Gw2HasFocus) gw2.FocusGw2();
                if (await WaitAsync(() => gw2.Gw2HasFocus, 1000))
                {
                    await Task.Delay(100);
                    if (gw2.Gw2HasFocus) return;
                }
            }
            throw new AbortException("Couldn't switch back to Guild Wars 2. Click the game and try again.");
        }

        /// <summary>
        /// Pastes text at the cursor in chat, opening chat first if needed, and leaves chat open for the player to send.
        /// Unsent text GW2 kept from earlier stays, like shift-clicking a link into a message.
        /// </summary>
        public static async Task InsertIntoChatAsync(string text, ChatDelays delays)
        {
            await ReleaseModifiersAsync();

            if (!GameService.Gw2Mumble.UI.IsTextInputFocused)
            {
                Stroke(VirtualKeyShort.RETURN, chatOpen: false);
                if (!await WaitAsync(() => GameService.Gw2Mumble.UI.IsTextInputFocused, 1000))
                    throw new AbortException($"Chat didn't open. Try again, or raise {delays.KeysSetting} in the settings.");
                await Task.Delay(delays.OpenChat);
            }

            await SetClipboardAsync(text);
            await CtrlStrokeAsync(VirtualKeyShort.KEY_V, delays.Keys);
        }

        /// <summary>
        /// Whispers the message to the player's own character so it shows in chat, then (if <paramref name="switchBackToSay"/>) switches chat back to /s.
        /// Chat that is already open is closed first; text typed into it stays and is handled as unsent text.
        /// </summary>
        public static async Task WhisperToSelfAsync(string message, ChatDelays delays, bool overwriteUnsentText, bool switchBackToSay = true)
        {
            string name = GameService.Gw2Mumble.PlayerCharacter.Name;
            if (string.IsNullOrEmpty(name)) throw new AbortException("Couldn't read your character name. Try again in a moment.");

            await ReleaseModifiersAsync();

            // Escape only goes to chat while it's open (Stroke checks); on its own it would open the game menu.
            if (GameService.Gw2Mumble.UI.IsTextInputFocused)
            {
                Stroke(VirtualKeyShort.ESCAPE, chatOpen: true);
                if (!await WaitAsync(() => !GameService.Gw2Mumble.UI.IsTextInputFocused, 1000))
                    throw new AbortException("Chat is open and couldn't be closed. Close it and try again.");
                await Task.Delay(delays.CloseChat);
            }

            Stroke(VirtualKeyShort.RETURN, chatOpen: false);
            if (!await WaitAsync(() => GameService.Gw2Mumble.UI.IsTextInputFocused, 1000))
                throw new AbortException($"Chat didn't open. Try again, or raise {delays.KeysSetting} in the settings.");
            await Task.Delay(delays.OpenChat);

            // GW2 keeps unsent text when chat loses focus; Enter brings it back and the whisper would be added to it.
            if (await ChatHasTextAsync(delays))
            {
                if (!overwriteUnsentText)
                {
                    if (IsSafe(chatOpen: true)) Keyboard.Stroke(VirtualKeyShort.END, true); // deselect, leave the text as it was
                    throw new AbortException("Chat has unsent text. Send or delete it, then try again.");
                }

                // The text is still selected from the check, so Backspace deletes all of it.
                Stroke(VirtualKeyShort.BACK, chatOpen: true);
                await Task.Delay(delays.Keys);

                // A missed key press would send the old text along with the whisper.
                if (await ChatHasTextAsync(delays))
                {
                    if (IsSafe(chatOpen: true)) Keyboard.Stroke(VirtualKeyShort.END, true);
                    throw new AbortException($"Couldn't clear the chat box. Try again, or raise {delays.KeysSetting} in the settings.");
                }
            }

            // GW2 sometimes drops a paste (e.g. on a frame hitch). An empty message box makes Enter close chat without
            // sending anything, so the whisper would silently not happen; check the box before sending and retype once.
            for (int attempt = 1; ; attempt++)
            {
                await TypeWhisperAsync(name, message, delays.Keys);

                string typed = await CopyChatTextAsync(delays); // leaves the text selected
                if (IsJustTheMessage(typed, name)) break;

                Log.Warn($"Whisper attempt {attempt}: the message box was {(typed == null ? "empty" : "not just the message")} before sending.");
                if (attempt == 2)
                {
                    if (IsSafe(chatOpen: true)) Keyboard.Stroke(VirtualKeyShort.END, true);
                    throw new AbortException($"The whisper wasn't typed correctly, so it wasn't sent. Try again, or raise {delays.KeysSetting} in the settings.");
                }

                if (typed != null)
                {
                    Stroke(VirtualKeyShort.BACK, chatOpen: true); // the text is selected, so this deletes all of it
                    await Task.Delay(delays.Keys);
                }
            }

            Stroke(VirtualKeyShort.RETURN, chatOpen: true);
            if (!await WaitAsync(() => !GameService.Gw2Mumble.UI.IsTextInputFocused, 1000))
                // An empty box means the whisper went out but chat stayed open; text left in it means it wasn't sent.
                await CloseEmptyChatAsync(delays, "The whisper may not have been sent; chat is still open.", "after sending the whisper");
            // Waits are only made before the next key: whatever the caller does next waits on its own.
            if (!switchBackToSay) return;
            await Task.Delay(delays.CloseChat);

            // Otherwise the next message the player types would also be whispered to themselves.
            // Enter on the now-empty box closes chat without sending anything (Escape could open the game menu).
            Stroke(VirtualKeyShort.RETURN, chatOpen: false);
            if (!await WaitAsync(() => GameService.Gw2Mumble.UI.IsTextInputFocused, 1000))
                throw new AbortException("Whisper sent, but chat didn't reopen to switch back to /s.");
            await Task.Delay(delays.OpenChat);
            await SetClipboardAsync("/s ");
            await CtrlStrokeAsync(VirtualKeyShort.KEY_V, delays.Keys);
            Stroke(VirtualKeyShort.RETURN, chatOpen: true);
            if (!await WaitAsync(() => !GameService.Gw2Mumble.UI.IsTextInputFocused, 1000))
                throw new AbortException("Whisper sent, but chat didn't close after switching back to /s.");
        }

        /// <summary>
        /// Closes chat if it's open with nothing in it (Enter on an empty box closes it without sending anything).
        /// Text in it is the player's, so it's left alone and <paramref name="textMessage"/> is thrown.
        /// Nothing is waited for after it closes: the caller waits before its next step.
        /// </summary>
        /// <param name="step">Where this happened, for the log.</param>
        public static async Task CloseEmptyChatAsync(ChatDelays delays, string textMessage, string step)
        {
            if (!GameService.Gw2Mumble.UI.IsTextInputFocused) return;

            if (await CopyChatTextAsync(delays) != null)
            {
                if (IsSafe(chatOpen: true)) Keyboard.Stroke(VirtualKeyShort.END, true); // deselect, leave the text as it was
                throw new AbortException(textMessage);
            }

            Log.Info($"Chat was open and empty {step}; closing it.");
            Stroke(VirtualKeyShort.RETURN, chatOpen: true);
            if (!await WaitAsync(() => !GameService.Gw2Mumble.UI.IsTextInputFocused, 1000))
                throw new AbortException(textMessage);
        }

        /// <summary>
        /// "/s " first switches out of any whisper channel left over from earlier, so "/w " starts fresh.
        /// Say is used because every player has it, unlike a guild channel.
        /// Tab moves from the whisper name to the message box.
        /// </summary>
        private static async Task TypeWhisperAsync(string name, string message, int delay)
        {
            foreach (string text in new[] { "/s ", "/w ", name, null, message })
            {
                if (text == null)
                {
                    Stroke(VirtualKeyShort.TAB, chatOpen: true);
                    await Task.Delay(delay);
                    continue;
                }

                await SetClipboardAsync(text);
                await CtrlStrokeAsync(VirtualKeyShort.KEY_V, delay);
            }
        }

        /// <summary>
        /// The message box should hold only the message. GW2 shows a pasted chat code as a link, so the copied text
        /// isn't compared with the message; instead, leftovers of the commands or the name mean a step was missed.
        /// </summary>
        private static bool IsJustTheMessage(string typed, string name) =>
            typed != null && !typed.Contains("/w") && !typed.Contains("/s") && !typed.Contains(name);

        /// <summary>A held hotkey modifier would turn Enter or V into other shortcuts.</summary>
        private static Task ReleaseModifiersAsync() =>
            WaitForModifiersReleasedAsync("Let go of Shift, Ctrl and Alt, then try again.", sendRelease: true);

        /// <summary>
        /// Selects everything in the open chat box and copies it (copy, not cut, so nothing is lost).
        /// The text stays selected afterwards.
        /// </summary>
        private static async Task<bool> ChatHasTextAsync(ChatDelays delays) => await CopyChatTextAsync(delays) != null;

        /// <summary>The open chat box's text, or null if it's empty. The text stays selected afterwards.</summary>
        private static async Task<string> CopyChatTextAsync(ChatDelays delays)
        {
            await SetClipboardAsync(DraftCheckMarker);
            await CtrlStrokeAsync(VirtualKeyShort.KEY_A, delays.Keys);
            await CtrlStrokeAsync(VirtualKeyShort.KEY_C, delays.Keys);
            await Task.Delay(delays.Copy);
            string copied = await ClipboardUtil.WindowsClipboardService.GetTextAsync();
            return string.IsNullOrEmpty(copied) || copied == DraftCheckMarker ? null : copied;
        }
    }
}
