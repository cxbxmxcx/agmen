using System.IO;
using System.Windows.Media.Imaging;

namespace Agmen.Services;

/// <summary>Whether a file is still there, and a small picture of it when it is an image Windows can read.</summary>
internal sealed record FilePreview(bool Exists, BitmapSource? Picture)
{
    private const long LargestFile = 100L << 20;
    private const long MostPixels = 120_000_000;

    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico" };

    /// <summary>
    /// Read a file's preview, scaled to cover the size given in pixels. Call it off the UI thread:
    /// a large picture, or a drive that has to fetch the file, takes a while. The file isn't kept open.
    /// </summary>
    internal static FilePreview Load(string path, int width, int height)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return new(false, null);
            if (!Images.Contains(file.Extension) || file.Length is 0 or > LargestFile) return new(true, null);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            long w = frame.PixelWidth, h = frame.PixelHeight;
            if (w <= 0 || h <= 0 || w * h > MostPixels) return new(true, null);

            stream.Position = 0;
            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            picture.StreamSource = stream;
            // One side is enough: the other keeps the picture's shape. Never larger than the picture itself.
            if (w * height > h * width) { if (h > height) picture.DecodePixelHeight = height; }
            else if (w > width) picture.DecodePixelWidth = width;
            picture.EndInit();
            picture.Freeze();
            return new(true, picture);
        }
        catch (Exception ex)
        {
            // A damaged picture, a format without a codec, or a file being written: the card goes without a picture.
            Log.Write($"files: no preview of {path}: {ex.GetType().Name}: {ex.Message}");
            return new(File.Exists(path), null);
        }
    }
}
