using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace GstBilling.Setup;

public static class Program
{
    [STAThread]
    public static void Main() => new Application().Run(new SetupWindow());
}

/// <summary>
/// Installs GST Billing for the signed-in Windows user, with no administrator rights: copies the program into a folder the user
/// can write to (the program keeps its database, backups and settings beside itself), adds Start menu and desktop shortcuts and an
/// entry in Windows' installed apps. Installing again over an existing copy replaces only the program's own files: the database,
/// backups, settings and logs are never touched, and uninstalling leaves them too.
/// </summary>
internal sealed class SetupWindow : Window
{
    private const string Product = "GST Billing", ProgramExe = "GstBilling.exe", FileList = "install-files.txt", Uninstaller = "uninstall.cmd";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GstBilling";
    private static readonly SolidColorBrush Navy = new(Color.FromRgb(0x0B, 0x1C, 0x4A)), Soft = new(Color.FromRgb(0x52, 0x60, 0x7F)), Error = new(Color.FromRgb(0xB4, 0x23, 0x18));

    private readonly TextBox folder = new() { Padding = new Thickness(6, 5, 6, 5), FontSize = 13 };
    private readonly CheckBox desktop = new() { Content = "Add a shortcut on the desktop", IsChecked = true, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button browse = new() { Content = "Change…", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button install = new() { Content = "Install", Padding = new Thickness(22, 7, 22, 7), IsDefault = true, FontWeight = FontWeights.SemiBold };
    private readonly Button close = new() { Content = "Cancel", Padding = new Thickness(18, 7, 18, 7), Margin = new Thickness(0, 0, 10, 0), IsCancel = true };
    private readonly ProgressBar bar = new() { Height = 8, Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), FontSize = 12.5 };
    private string? installed;

    public SetupWindow()
    {
        Title = $"{Product} Setup";
        Width = 560; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        var existing = Registry.CurrentUser.OpenSubKey(UninstallKey)?.GetValue("InstallLocation") as string;
        folder.Text = existing is { Length: > 0 } ? existing
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Product);
        if (existing is { Length: > 0 }) install.Content = "Update";
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFolderDialog { Title = "Where to install GST Billing", InitialDirectory = Directory.Exists(folder.Text) ? folder.Text : null };
            if (dialog.ShowDialog(this) == true) folder.Text = Path.Combine(dialog.FolderName, Product);
        };
        install.Click += async (_, _) => await Install();
        close.Click += (_, _) => Close();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0), Children = { close, install } };
        var where = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right);
        where.Children.Add(browse);
        where.Children.Add(folder);
        Content = new Border
        {
            Padding = new Thickness(28, 24, 28, 22),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = existing is { Length: > 0 } ? $"Update {Product}" : $"Install {Product}", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Navy },
                    new TextBlock
                    {
                        Text = existing is { Length: > 0 }
                            ? "The program is replaced with this version. Your invoices, customers, settings and backups are kept."
                            : "GST Billing keeps its database, backups and settings in the folder it is installed in. Choose a folder you can write to, such as the one suggested.",
                        TextWrapping = TextWrapping.Wrap, Foreground = Soft, Margin = new Thickness(0, 6, 0, 18), FontSize = 13,
                    },
                    new TextBlock { Text = "Install folder", FontWeight = FontWeights.SemiBold, Foreground = Navy },
                    where, desktop, bar, status, buttons,
                },
            },
        };
    }

    private async Task Install()
    {
        if (installed is not null) { Start(installed); Close(); return; }
        var target = folder.Text.Trim();
        try
        {
            target = Path.GetFullPath(target);
            if (Running(target)) throw new InvalidOperationException("GST Billing is open from this folder. Close it, then press Install again.");
            Directory.CreateDirectory(target);
            var probe = Path.Combine(target, ".setup-write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            Show(problem is UnauthorizedAccessException ? "This folder cannot be written to. Choose another one, such as the one first suggested." : problem.Message, error: true);
            return;
        }

        foreach (var control in new Control[] { install, close, browse, folder, desktop }) control.IsEnabled = false;
        bar.Visibility = Visibility.Visible;
        Show("Installing…");
        var progress = new Progress<double>(x => bar.Value = x * 100);
        var addDesktop = desktop.IsChecked == true;
        try
        {
            await Task.Run(() => Copy(target, progress, addDesktop));
            installed = target;
            Show("GST Billing is installed. You can open it from the Start menu" + (addDesktop ? " or the desktop." : "."));
            install.Content = "Open GST Billing";
            close.Content = "Close";
            install.IsEnabled = close.IsEnabled = true;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            Show("Installing stopped: " + problem.Message, error: true);
            foreach (var control in new Control[] { install, close, browse, folder, desktop }) control.IsEnabled = true;
        }
    }

    /// <summary>Unpacks the program, then records what it put there, so uninstalling removes only that.</summary>
    private static void Copy(string target, IProgress<double> progress, bool addDesktop)
    {
        using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("This setup file is incomplete. Get a new copy.");
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
        var root = target.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var programFiles = new List<string>();
        var entries = zip.Entries.Where(x => !x.FullName.EndsWith('/')).ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var path = Path.GetFullPath(Path.Combine(target, entry.FullName));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The setup file is damaged.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
            // The business's logo pictures are kept on uninstall, like the data.
            if (!entry.FullName.StartsWith("logo/", StringComparison.OrdinalIgnoreCase)) programFiles.Add(entry.FullName.Replace('/', '\\'));
            progress.Report((i + 1.0) / entries.Count);
        }
        File.WriteAllLines(Path.Combine(target, FileList), programFiles);

        var exe = Path.Combine(target, ProgramExe);
        var startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), $"{Product}.lnk");
        var desktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{Product}.lnk");
        Shortcut(startMenu, exe, target);
        if (addDesktop) Shortcut(desktopLink, exe, target);
        File.WriteAllText(Path.Combine(target, Uninstaller), UninstallScript(startMenu, desktopLink), Encoding.ASCII);

        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", Product);
        key.SetValue("DisplayVersion", typeof(SetupWindow).Assembly.GetName().Version?.ToString(3) ?? "");
        key.SetValue("Publisher", Product);
        key.SetValue("InstallLocation", target);
        key.SetValue("DisplayIcon", exe);
        key.SetValue("UninstallString", $"\"{Path.Combine(target, Uninstaller)}\"");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)(programFiles.Sum(x => new FileInfo(Path.Combine(target, x)).Length) / 1024), RegistryValueKind.DWord);
    }

    private static void Shortcut(string link, string exe, string folder)
    {
        var shell = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows could not make the shortcut.");
        dynamic host = Activator.CreateInstance(shell)!;
        dynamic shortcut = host.CreateShortcut(link);
        shortcut.TargetPath = exe;
        shortcut.WorkingDirectory = folder;
        shortcut.IconLocation = exe + ",0";
        shortcut.Description = "GST invoices and records";
        shortcut.Save();
    }

    /// <summary>Removes the program's own files, its shortcuts and its entry. The database, backups, settings, logs and logo stay.</summary>
    private static string UninstallScript(string startMenu, string desktopLink) => string.Join("\r\n",
        "@echo off",
        "setlocal",
        "cd /d \"%~dp0\"",
        "echo This removes the GST Billing program.",
        "echo Your database, backups, settings and logo stay in %~dp0",
        "choice /m \"Remove GST Billing\"",
        "if errorlevel 2 exit /b 0",
        "tasklist /fi \"imagename eq GstBilling.exe\" | find /i \"GstBilling.exe\" >nul && (echo Close GST Billing first, then try again. & pause & exit /b 1)",
        $"for /f \"usebackq delims=\" %%f in (\"{FileList}\") do del /f /q \"%%f\" 2>nul",
        $"del /f /q \"{startMenu}\" 2>nul",
        $"del /f /q \"{desktopLink}\" 2>nul",
        $"reg delete \"HKCU\\{UninstallKey}\" /f >nul 2>nul",
        $"del /f /q \"{FileList}\" 2>nul",
        "echo GST Billing was removed. Your data was kept.",
        "pause",
        "(goto) 2>nul & del \"%~f0\"",
        "");

    private static bool Running(string folder) => Process.GetProcessesByName("GstBilling").Any(x =>
    {
        try { return x.MainModule?.FileName?.StartsWith(folder, StringComparison.OrdinalIgnoreCase) == true; }
        catch (Exception problem) when (problem is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    });

    private static void Start(string folder)
    {
        try { Process.Start(new ProcessStartInfo(Path.Combine(folder, ProgramExe)) { WorkingDirectory = folder, UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private void Show(string text, bool error = false)
    {
        status.Text = text;
        status.Foreground = error ? Error : Soft;
    }
}
