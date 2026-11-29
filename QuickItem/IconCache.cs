using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Blish_HUD;
using Bytex.ModuleShared;

namespace Bytex.QuickItem
{
    /// <summary>
    /// Item icons as pixels, for finding them on screen. First from the PNG Blish HUD's asset cache saved for the bars'
    /// icons (they draw the same asset, so it's usually there); else from the module's icons folder, downloaded once from
    /// the render service.
    /// </summary>
    internal sealed class IconCache : IDisposable
    {
        private static readonly Logger Logger = Logger.GetLogger<IconCache>();

        private readonly string _directory;
        private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        private readonly ConcurrentDictionary<int, BgraImage> _decoded = new ConcurrentDictionary<int, BgraImage>();

        public IconCache(string directory)
        {
            _directory = Path.Combine(directory, "icons");
            Directory.CreateDirectory(_directory);
        }

        /// <returns>The icon, and where it came from (for the use's log).</returns>
        public async Task<(BgraImage image, string source)> GetAsync(BarItem item, CancellationToken ct)
        {
            int assetId = item.AssetId;
            if (assetId == 0) throw new AbortException("This item has no icon to look for. Choose it again.");
            if (_decoded.TryGetValue(assetId, out var cached)) return (cached, "memory");

            var fromBlish = FromBlishCache(assetId);
            if (fromBlish != null)
            {
                _decoded[assetId] = fromBlish;
                return (fromBlish, "Blish HUD's asset cache");
            }

            string path = Path.Combine(_directory, assetId + ".png");
            string source = "the module's icons folder";
            byte[] file = null;
            if (File.Exists(path))
            {
                try { file = File.ReadAllBytes(path); }
                catch (IOException ex) { Logger.Warn(ex, $"Couldn't read {path}; downloading it again."); }
            }

            if (file == null)
            {
                source = "the render service";
                try
                {
                    using (var response = await _http.GetAsync(item.Icon, ct))
                    {
                        response.EnsureSuccessStatusCode();
                        file = await response.Content.ReadAsByteArrayAsync();
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is WebException)
                {
                    Logger.Warn(ex, $"Couldn't download the icon {item.Icon}.");
                    Blocked.Check(ex);
                    throw new AbortException("Couldn't download the item's icon. Try again.");
                }

                try { File.WriteAllBytes(path, file); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Still usable this session.
                    Logger.Warn(ex, $"Couldn't save {path}.");
                    Blocked.Check(ex, path);
                }
            }

            BgraImage image;
            try
            {
                image = ScreenGrab.Decode(file);
            }
            catch (ArgumentException ex)
            {
                // Not an image (a cut-off download): drop it so the next try downloads it again.
                Logger.Warn(ex, $"The icon {path} couldn't be read.");
                try { File.Delete(path); } catch (Exception) { }
                throw new AbortException("Couldn't read the item's icon. Try again.");
            }
            _decoded[assetId] = image;
            return (image, source);
        }

        /// <summary>
        /// The icon from the file Blish HUD saved when it downloaded the asset (from its asset mirror) for drawing; null if
        /// it isn't there or can't be used yet.
        /// </summary>
        private static BgraImage FromBlishCache(int assetId)
        {
            try
            {
                if (!GameService.Content.DatAssetCache.TryGetLocalTexturePath(assetId, out string path)) return null;
                byte[] file;
                // Blish HUD may still be writing it; its docs ask readers to let it.
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var copy = new MemoryStream())
                {
                    stream.CopyTo(copy);
                    file = copy.ToArray();
                }
                // A file still being written is cut short; a whole PNG ends with its IEND chunk.
                if (!EndsWithIend(file)) return null;
                return ScreenGrab.Decode(file);
            }
            catch (Exception ex)
            {
                Logger.Debug(ex, $"Couldn't use Blish HUD's cached icon {assetId}; using the module's own.");
                return null;
            }
        }

        private static bool EndsWithIend(byte[] file)
        {
            // The IEND chunk's type, then its 4-byte CRC, are a PNG's last 8 bytes.
            int at = file.Length - 8;
            return at >= 0 && file[at] == (byte)'I' && file[at + 1] == (byte)'E' && file[at + 2] == (byte)'N' && file[at + 3] == (byte)'D';
        }

        public void Dispose() => _http.Dispose();
    }
}
