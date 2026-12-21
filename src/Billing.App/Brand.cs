using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Billing.Data;

namespace Billing.App;

/// <summary>
/// The pictures shown on the sign-in panel and the menu. A business can use its own: put logo.png (wide, about 464 × 436)
/// and emblem.png (square, for the narrow menu) in the "logo" folder of the data folder. Otherwise the built-in ones are used.
/// The picture shown while starting is logo\splash.png (about 640 × 460), see <see cref="StartScreen"/>.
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

/// <summary>
/// The picture shown while the program starts: logo\splash.png in the data folder when the business has one, otherwise the
/// built-in picture. Shown before the database is opened, so it finds the folder the same way the database does.
/// </summary>
public sealed class StartScreen
{
    private readonly SplashScreen? builtIn;
    private readonly Window? own;

    public StartScreen()
    {
        if (Load(Path.Combine(AppPaths.ForProgram(AppContext.BaseDirectory).Root, "logo", "splash.png")) is not { } picture)
        {
            builtIn = new SplashScreen("assets/splash.png");
            builtIn.Show(autoClose: false);
            return;
        }
        own = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            SizeToContent = SizeToContent.WidthAndHeight, Title = "GST Billing",
            Content = new Image { Source = picture, Width = picture.PixelWidth, Height = picture.PixelHeight, Stretch = Stretch.Uniform },
        };
        own.Show();
        Application.Current.MainWindow = null; // the program's own window, made next, is the main one, not this picture
    }

    public void Close(TimeSpan fade)
    {
        if (builtIn is not null) builtIn.Close(fade);
        else own?.Close();
    }

    private static BitmapSource? Load(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            using var stream = File.OpenRead(file);
            return BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        }
        catch (Exception problem) when (problem is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException)
        {
            return null; // an unreadable picture falls back to the built-in one
        }
    }
}
