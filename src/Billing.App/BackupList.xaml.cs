using System.IO;
using System.Windows;
using System.Windows.Controls;
using Billing.Data;
using Microsoft.Win32;

namespace Billing.App;

public partial class BackupList : UserControl
{
    private sealed record Row(string Path, string When, string Kind)
    {
        public override string ToString() => $"{When}, {Kind}"; // read out by screen readers
    }

    private readonly Backups backups = new(App.Db);
    private Session? session;
    private Action restored = () => { };
    public event Action? Made;

    public BackupList()
    {
        InitializeComponent();
        Files.SelectionChanged += (_, _) => RestoreSelected.IsEnabled = Files.SelectedItem is not null;
    }

    /// <param name="session">Null only when the database is missing, so nobody can sign in.</param>
    public void Open(Session? session, Action restored)
    {
        (this.session, this.restored) = (session, restored);
        Create.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        Refresh();
    }

    private void Refresh()
    {
        var rows = backups.List().ConvertAll(x => new Row(x.Path, $"{x.Info.CreatedAt.ToLocalTime():d MMM yyyy, h:mm tt}", x.Info.Kind switch
        {
            BackupKind.Daily => "Daily", BackupKind.BeforeRestore => "Before a restore", BackupKind.BeforeUpgrade => "Before an upgrade", _ => "Made by you",
        }));
        Files.ItemsSource = rows;
        Files.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        RestoreSelected.Visibility = Files.Visibility;
        RestoreSelected.IsEnabled = false;
        if (session is null && rows.Count > 0) Files.SelectedIndex = 0;
    }

    private async void BackUp(object sender, RoutedEventArgs e)
    {
        var name = "";
        await Ui.Run(this, Feedback, () => name = Path.GetFileName(backups.Create(session!).Path), () =>
        {
            Refresh();
            Feedback.Success($"Backup saved as {name}");
            Made?.Invoke();
        });
    }

    private async void Restore(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is Row row) await Restore(row.Path, row.When);
    }

    private async void Browse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose a backup", Filter = $"GST Billing backup|*{Backups.Extension}", AddToRecent = false };
        if (dialog.ShowDialog() == true) await Restore(dialog.FileName, Path.GetFileName(dialog.FileName));
    }

    private async Task Restore(string file, string description)
    {
        var warning = session is null
            ? $"Restore the backup from {description}?\n\nAnything entered after that backup will not be in it."
            : $"Replace everything in GST Billing with the backup from {description}?\n\nAnything entered after that backup will be removed. Your current data is backed up first.";
        warning += "\n\nAfter restoring, check the next invoice number, so that a number already given to a customer is not used again.";
        if (MessageBox.Show(Window.GetWindow(this)!, warning, "Restore a backup", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        await Ui.Run(this, Feedback, () => backups.Restore(file, session), restored);
    }
}
