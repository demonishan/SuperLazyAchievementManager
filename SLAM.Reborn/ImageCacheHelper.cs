using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
namespace SLAM.Reborn {
  public static class ImageCacheHelper {
    private const int MaxMemoryCacheEntries = 800;
    private static readonly ConcurrentDictionary<string, BitmapImage> _memoryCache = new ConcurrentDictionary<string, BitmapImage>();
    public static async Task<BitmapImage> GetImageAsync(string url, string cachePath, CancellationToken cancellationToken = default) {
      if (string.IsNullOrEmpty(cachePath)) return null;
      if (_memoryCache.TryGetValue(cachePath, out var cachedImage)) return cachedImage;
      var dir = Path.GetDirectoryName(cachePath);
      if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
      bool hasLocalFile = File.Exists(cachePath) && new FileInfo(cachePath).Length > 0;
      if (!hasLocalFile && !string.IsNullOrEmpty(url) && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) {
        try {
          using (var client = new WebClient())
          using (cancellationToken.Register(() => client.CancelAsync())) {
            var data = await client.DownloadDataTaskAsync(url);
            if (!cancellationToken.IsCancellationRequested && data.Length > 0) File.WriteAllBytes(cachePath, data);
          }
        } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"ImageCacheHelper Download Error: {ex.Message}"); }
      }
      if (cancellationToken.IsCancellationRequested) return null;
      if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0) {
        try {
          byte[] fileBytes = File.ReadAllBytes(cachePath);
          var bitmap = new BitmapImage();
          using (var ms = new MemoryStream(fileBytes)) {
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
          }
          bitmap.Freeze();
          if (_memoryCache.Count >= MaxMemoryCacheEntries) _memoryCache.Clear();
          _memoryCache[cachePath] = bitmap;
          return bitmap;
        } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"ImageCacheHelper Load Error: {ex.Message}"); }
      }
      return null;
    }
  }
}
