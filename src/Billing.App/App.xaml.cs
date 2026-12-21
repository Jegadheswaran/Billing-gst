using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Billing.Core;
using Billing.Data;

namespace Billing.App;

public partial class App : Application
{
    private const string InstanceName = @"Local\GstBilling.7D0B6A52";
    private Mutex? instance;

    public static Database Db { get; private set; } = null!;
    /// <summary>
    /// Email verification codes and security notices, by the Invoxify email service. Nothing to set up: the service address and its
    /// public receipt key are built into the program (InvoxifyEmailServiceUrl and InvoxifyEmailReceiptKey in Billing.App.csproj).
    /// </summary>
    public static IOtpService Messenger { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(initiallyOwned: true, InstanceName, out var first);
        if (!first && !TakeOver())
        {
            Shutdown();
            return;
        }

        // Closed by hand, because a message shown while it is open would disappear together with it.
        var loading = new SplashScreen("assets/splash.png");
        loading.Show(autoClose: false);

        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            args.Handled = true;
            MessageBox.Show("Something went wrong and the last action may not have finished. Check your latest entry before continuing.\n\nDetails were saved in the logs folder.",
                "GST Billing", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        try
        {
            Db = new Database(AppPaths.ForProgram(AppContext.BaseDirectory));
            Messenger = new ManagedOtpClient(EmailService.Url, EmailService.ReceiptKey,
                () => SecretVault.Get(EmailService.InstallationSecret), value => SecretVault.Set(EmailService.InstallationSecret, value));
            var state = Db.Inspect();
            if (state == DatabaseState.Ready) { Db.AdoptCurrentName(); new Backups(Db).UpgradeIfNeeded(); } // backed up first, then upgraded once
            var window = new MainWindow();
            window.Show(state);
            window.Show();
            loading.Close(SystemParameters.ClientAreaAnimation ? TimeSpan.FromMilliseconds(180) : TimeSpan.Zero);
            if (state == DatabaseState.Ready) _ = Task.Run(() => DailyBackup(refresh: false));
        }
        catch (Exception problem)
        {
            loading.Close(TimeSpan.Zero);
            if (problem is not BillingException) Log(problem);
            MessageBox.Show(problem is BillingException ? problem.Message : "GST Billing could not start. Details were saved in the logs folder.\n\n" + problem.Message,
                "GST Billing", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (Db is not null && File.Exists(Db.Paths.Database) && e.ApplicationExitCode == 0) DailyBackup(refresh: true);
        instance?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Runs at start, in case the program was not closed properly, and again on closing to include the day's work.</summary>
    private static void DailyBackup(bool refresh)
    {
        lock (Db)
            try { new Backups(Db).CreateDaily(refresh); }
            catch (Exception problem)
            {
                Log(problem);
                MessageBox.Show($"The automatic backup could not be made.\n\n{problem.Message}", "GST Billing", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
    }

    /// <summary>Records technical details only. Passwords and invoice contents are never written here.</summary>
    public static void Log(Exception problem)
    {
        try
        {
            if (Db is null) return;
            Directory.CreateDirectory(Db.Paths.Logs);
            File.AppendAllText(Path.Combine(Db.Paths.Logs, $"{DateTime.Now:yyyy-MM}.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {problem}\n\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Another copy exists. If it has a window, show that one. If it is still closing, for example while it finishes the daily backup, wait for it and then start normally.
    /// </summary>
    private bool TakeOver()
    {
        for (var waited = Stopwatch.StartNew(); waited.Elapsed < TimeSpan.FromSeconds(20);)
        {
            if (BringOtherForward()) return false;
            try
            {
                if (instance!.WaitOne(200)) return true;
            }
            catch (AbandonedMutexException)
            {
                return true; // the other copy has ended, and this one now holds the lock
            }
        }
        MessageBox.Show("GST Billing is already running but is not responding. Wait a minute and try again, or restart the computer.", "GST Billing", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private static bool BringOtherForward()
    {
        var found = false;
        using var current = Process.GetCurrentProcess();
        foreach (var other in Process.GetProcessesByName(current.ProcessName))
            using (other)
                if (other.Id != current.Id && other.MainWindowHandle != 0)
                {
                    if (IsIconic(other.MainWindowHandle)) ShowWindow(other.MainWindowHandle, 9);
                    SetForegroundWindow(other.MainWindowHandle);
                    found = true;
                }
        return found;
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
}
