using System;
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
                await ClipboardUtil.WindowsClipboardService.SetTextAsync(Text ?? "");
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Couldn't restore the clipboard.");
            }
        }
    }
}
