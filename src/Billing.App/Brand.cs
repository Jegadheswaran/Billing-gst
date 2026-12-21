using System.IO;
using System.Windows.Media.Imaging;

namespace Billing.App;

/// <summary>
/// The pictures shown on the sign-in panel and the menu. A business can use its own: put logo.png (wide, about 464 × 436)
/// and emblem.png (square, for the narrow menu) in the "logo" folder of the data folder. Otherwise the built-in ones are used.
/// </summary>
public static class Brand
{
    public static BitmapSource Picture(string file)
    {
        var own = Path.Combine(App.Db.Paths.Root, "logo", file);
        if (File.Exists(own))
        {
            try
            {
                using var stream = File.OpenRead(own);
                return BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.MaxBy(x => x.PixelWidth)!;
            }
            catch (Exception problem) when (problem is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException)
            {
                // an unreadable picture falls back to the built-in one
            }
        }
        return BitmapDecoder.Create(new Uri($"pack://application:,,,/Assets/{file}"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.MaxBy(x => x.PixelWidth)!;
    }
}
