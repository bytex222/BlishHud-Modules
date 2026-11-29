using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Blish_HUD;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// The text that was on the clipboard before a module used it behind the player's back (typing into chat through it),
    /// to put back afterwards: <c>var saved = await SavedClipboard.SaveAsync();</c> … <c>finally { if (saved != null) await
    /// saved.RestoreAsync(); }</c>. An empty clipboard is put back as empty, so the text typed last isn't left behind.
    /// Only text is kept: Blish HUD's clipboard service reads nothing else, so a copied picture or file isn't.
    /// </summary>
    internal sealed class SavedClipboard
    {
        private static readonly Logger Logger = Logger.GetLogger(typeof(SavedClipboard));

        [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
        [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();

        private bool _restored;

        /// <summary>The text that was on the clipboard; null if there was none.</summary>
        public string Text { get; }

        private SavedClipboard(string text) => Text = text;

        public static async Task<SavedClipboard> SaveAsync() =>
            new SavedClipboard(await ClipboardUtil.WindowsClipboardService.GetTextAsync());

        /// <summary>Puts the text back, the first time it's called; later calls do nothing. A failure is logged, not thrown.</summary>
        public async Task RestoreAsync()
        {
            if (_restored) return;
            _restored = true;
            try
            {
                // SetTextAsync throws on empty text, so an empty clipboard is put back by clearing it.
                if (string.IsNullOrEmpty(Text)) await ClearAsync();
                else await ClipboardUtil.WindowsClipboardService.SetTextAsync(Text);
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Couldn't restore the clipboard.");
            }
        }

        /// <summary>Empties the clipboard, trying again for a moment if another program has it open.</summary>
        private static async Task ClearAsync()
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    try
                    {
                        if (EmptyClipboard()) return;
                    }
                    finally
                    {
                        CloseClipboard();
                    }
                }
                await Task.Delay(20);
            }
            throw new InvalidOperationException("The clipboard stayed in use by another program.");
        }
    }
}
