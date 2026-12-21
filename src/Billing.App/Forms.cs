using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Billing.Core;

namespace Billing.App;

/// <summary>A labelled list to choose one value from.</summary>
public sealed class ChoiceField : StackPanel
{
    private sealed record Option(object? Value, string Name)
    {
        public override string ToString() => Name;
    }

    private readonly ComboBox list = new();
    public event Action? Changed;

    public ChoiceField(string label, params (object? Value, string Name)[] options)
    {
        Margin = new Thickness(0, 0, 0, 13);
        var text = new TextBlock { Text = label, Style = Ui.Style("FieldLabel") };
        Children.Add(text);
        Children.Add(list);
        AutomationProperties.SetLabeledBy(list, text);
        list.ItemsSource = options.Select(x => new Option(x.Value, x.Name)).ToList();
        list.SelectedIndex = 0;
        list.SelectionChanged += (_, _) => Changed?.Invoke();
    }

    public object? Value
    {
        get => ((Option?)list.SelectedItem)?.Value;
        set => list.SelectedItem = list.Items.Cast<Option>().FirstOrDefault(x => Equals(x.Value, value)) ?? list.SelectedItem;
    }
}

/// <summary>A date that can be typed, such as 20-12-2026, or picked from a calendar.</summary>
public sealed class DateField : StackPanel
{
    private static readonly string[] Formats = ["d-M-yyyy", "d/M/yyyy", "d.M.yyyy", "d-M-yy", "d/M/yy", "ddMMyyyy"];
    private readonly string name;
    private readonly TextBox box = new() { MaxLength = 10, Padding = new Thickness(7, 0, 30, 0) };
    public event Action? Changed;

    public DateField(string label, DateOnly? value = null)
    {
        name = label;
        Margin = new Thickness(0, 0, 0, 13);
        var text = new TextBlock { Text = label, Style = Ui.Style("FieldLabel") };
        var open = new Button { Content = Ui.Icon(Glyph.Calendar, 13), Style = Ui.Style("Quiet"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MinHeight = 22, MinWidth = 26, Focusable = false, Padding = new Thickness(0), Margin = new Thickness(0, 0, 3, 0) };
        AutomationProperties.SetName(open, $"Calendar for {label}");
        var calendar = new System.Windows.Controls.Calendar { Language = System.Windows.Markup.XmlLanguage.GetLanguage("en-IN") };
        var popup = new Popup { PlacementTarget = box, StaysOpen = false, AllowsTransparency = true, Child = new Border { Background = Brushes.White, Child = calendar } };
        open.Click += (_, _) =>
        {
            calendar.DisplayDate = (Parse() ?? App.Db.Today).ToDateTime(default);
            popup.IsOpen = true;
        };
        calendar.SelectedDatesChanged += (_, _) =>
        {
            if (calendar.SelectedDate is not { } date || !popup.IsOpen) return;
            Value = DateOnly.FromDateTime(date);
            popup.IsOpen = false;
            box.Focus();
        };
        var boxes = new Grid();
        boxes.Children.Add(box);
        boxes.Children.Add(open);
        Children.Add(text);
        Children.Add(boxes);
        Children.Add(popup);
        AutomationProperties.SetLabeledBy(box, text);
        Value = value;
        box.TextChanged += (_, _) => Changed?.Invoke();
        box.LostKeyboardFocus += (_, _) => { if (Parse() is { } date) Value = date; };
    }

    private DateOnly? Parse() => DateOnly.TryParseExact(box.Text.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <summary>Null when empty. Text that is not a date is refused with a message.</summary>
    public DateOnly? Value
    {
        get => box.Text.Trim().Length == 0 ? null : Parse() ?? throw new BillingException($"{name}: type the date like 20-12-2026.");
        set
        {
            var text = value is { } date ? Ui.Date(date) : "";
            if (box.Text != text) box.Text = text;
        }
    }

    public DateOnly Required => Value ?? throw new BillingException($"{name}: enter a date.");
}

/// <summary>A text box that offers matching records while typing. Any text may also be left as typed.
/// As a drop-down it shows only matches for what is typed; the arrow button (or the Down key in an empty box) lists everything,
/// and typing after that narrows the list again. Entering the box selects its text, so typing starts a new search at once.</summary>
public sealed class SuggestBox : StackPanel
{
    private sealed record Match(object Value, string Main, string Detail)
    {
        public override string ToString() => Main;
    }

    private readonly ListBox list = new() { MaxHeight = 260, BorderThickness = new Thickness(0), Focusable = false };
    private readonly TextBlock emptyState = new() { Text = "No matching records", Style = Ui.Style("Small"), Margin = new Thickness(12, 10, 12, 11), TextWrapping = TextWrapping.Wrap };
    private readonly Popup popup;
    private readonly Func<string, IEnumerable<(object, string, string)>> source;
    private readonly bool dropdown;
    private bool quiet;
    public TextBox Box { get; } = new();
    public event Action<object>? Chosen;
    public bool IsOffering => popup.IsOpen && list.SelectedItem is not null;

    /// <param name="label">Shown above the box, or only read out by screen readers when <paramref name="compact"/>.</param>
    /// <param name="dropdown">Has a button that lists every record; otherwise matches appear only while typing.</param>
    public SuggestBox(string label, Func<string, IEnumerable<(object Value, string Main, string Detail)>> source, bool compact = false, bool dropdown = false)
    {
        (this.source, this.dropdown) = (source, dropdown);
        Margin = new Thickness(0, 0, 0, compact ? 0 : 13);
        if (!compact) Children.Add(new TextBlock { Text = label, Style = Ui.Style("FieldLabel") });
        if (dropdown)
        {
            Box.Padding = new Thickness(Box.Padding.Left, 0, 30, 0);
            var open = new Button { Content = Ui.Icon(Glyph.Down, 11, "InkSoft"), Style = Ui.Style("Quiet"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MinHeight = 24, MinWidth = 28, Padding = new Thickness(0), Focusable = false, Margin = new Thickness(0, 0, 2, 0) };
            AutomationProperties.SetName(open, $"Show all for {label}");
            open.Click += (_, _) => { if (popup!.IsOpen) popup.IsOpen = false; else { if (!Box.IsKeyboardFocused) Box.Focus(); Offer(all: true); } };
            Children.Add(new Grid { Children = { Box, open } });
            // A click into the box selects its text, as entering it with Tab does.
            Box.PreviewMouseLeftButtonDown += (_, e) => { if (Box.IsKeyboardFocused) return; Box.Focus(); e.Handled = true; };
        }
        else Children.Add(Box);
        AutomationProperties.SetName(Box, label);
        AutomationProperties.SetName(list, "Suggestions");
        list.ItemTemplate = Ui.SuggestionTemplate;
        var results = new Grid();
        results.Children.Add(list);
        results.Children.Add(emptyState);
        popup = new Popup
        {
            PlacementTarget = Box, StaysOpen = true, AllowsTransparency = true, Focusable = false,
            Child = new Border { Background = Brushes.White, BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(1), MinWidth = 300, MaxWidth = 520, Child = results },
        };
        Children.Add(popup);
        Box.TextChanged += (_, _) => { if (!quiet && IsLoaded) Offer(); };
        Box.PreviewKeyDown += OnKey;
        Box.GotKeyboardFocus += (_, _) =>
        {
            if (!dropdown) { if (Box.Text.Length == 0) Offer(); return; }
            Box.SelectAll(); // nothing is listed until something is typed or the arrow button is used
        };
        Box.LostKeyboardFocus += (_, _) => popup.IsOpen = false;
        Unloaded += (_, _) => popup.IsOpen = false;
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem { Content: Match match })
            {
                // Select before the click can move focus away from the text box and close the popup.
                Choose(match);
                e.Handled = true;
            }
        };
    }

    /// <summary>Set without offering suggestions.</summary>
    public string Text
    {
        get => Box.Text;
        set { quiet = true; Box.Text = value; quiet = false; }
    }

    /// <param name="all">Everything, whatever is typed: the drop-down on entering.</param>
    private void Offer(bool all = false)
    {
        if (dropdown && !all && Box.Text.Trim().Length == 0) { popup.IsOpen = false; return; } // an empty box lists nothing
        var matches = source(all ? "" : Box.Text.Trim()).Take(dropdown ? 500 : 30).Select(x => new Match(x.Item1, x.Item2, x.Item3)).ToList();
        list.ItemsSource = matches;
        list.SelectedIndex = dropdown && !all && matches.Count > 0 && Box.Text.Trim().Length > 0 ? 0 : -1;
        emptyState.Visibility = matches.Count == 0 && dropdown ? Visibility.Visible : Visibility.Collapsed;
        if (dropdown) ((Border)popup.Child).MinWidth = Math.Max(300, Box.ActualWidth);
        popup.IsOpen = Box.IsKeyboardFocused && (matches.Count > 0 || dropdown);
    }

    /// <summary>True while the typed text matches nothing in the list.</summary>
    public bool Unmatched => Box.Text.Trim().Length > 0 && !source(Box.Text.Trim()).Any(x => string.Equals(x.Item2, Box.Text.Trim(), StringComparison.OrdinalIgnoreCase));

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && !popup.IsOpen) Offer(all: dropdown && Box.Text.Trim().Length == 0);
        if (!popup.IsOpen) return;
        switch (e.Key)
        {
            case Key.Down or Key.Up:
                if (list.Items.Count == 0) { e.Handled = true; break; }
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, list.Items.Count - 1);
                list.ScrollIntoView(list.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter when list.SelectedItem is Match match:
                Choose(match);
                e.Handled = true;
                break;
            case Key.Escape:
                popup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void Choose(Match match)
    {
        Text = match.Main;
        popup.IsOpen = false;
        Box.CaretIndex = Box.Text.Length;
        Chosen?.Invoke(match.Value);
    }
}

public static partial class Ui
{
    public static string Date(DateOnly date) => date.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);

    public static readonly DataTemplate SuggestionTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <StackPanel Margin="5,4"><TextBlock Text="{Binding Main, Mode=OneWay}" FontSize="13.5" Foreground="#0B1C4A" TextTrimming="CharacterEllipsis" />
            <TextBlock Text="{Binding Detail, Mode=OneWay}" FontSize="12" Foreground="#52607F" TextTrimming="CharacterEllipsis" /></StackPanel>
        </DataTemplate>
        """);

    public static decimal? NumberOrNull(string text, string name)
    {
        var clean = text.Replace(",", "").Replace("₹", "").Trim();
        if (clean.Length == 0) return null;
        return decimal.TryParse(clean, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) && Math.Abs(value) < 1_000_000_000
            ? value : throw new BillingException($"{name}: enter a number.");
    }

    /// <summary>Null for empty text and for text that is not a number yet, such as while it is typed.</summary>
    public static decimal? NumberOrNullSafe(string text)
    {
        try { return NumberOrNull(text, ""); }
        catch (BillingException) { return null; }
    }

    public static decimal Number(string text, string name) => NumberOrNull(text, name) ?? throw new BillingException($"{name}: enter a number.");

    public static TextBlock Text(string text, string style = "Body", double below = 0) => new() { Text = text, Style = Style(style), Margin = new Thickness(0, 0, 0, below) };

    public static Button Button(string text, string style, Action click)
    {
        var button = new Button { Content = text, Style = Style(style), VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => click();
        return button;
    }

    public static StackPanel Stack(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    /// <summary>Places the children side by side with a gap. Those that do not fit go to the next line.</summary>
    public static WrapPanel Row(double gap, params FrameworkElement[] children)
    {
        var panel = new WrapPanel();
        foreach (var child in children)
        {
            child.Margin = new Thickness(child.Margin.Left, child.Margin.Top, gap, child.Margin.Bottom);
            panel.Children.Add(child);
        }
        return panel;
    }

    /// <summary>Columns that share the width by weight, with a gap between them.</summary>
    public static Grid Columns(double gap, params (double Weight, UIElement Child)[] cells)
    {
        var grid = new Grid();
        foreach (var (weight, child) in cells)
        {
            if (grid.ColumnDefinitions.Count > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            Grid.SetColumn(child, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
            grid.Children.Add(child);
        }
        return grid;
    }

    /// <summary>A page: title and buttons on top, and the rest filling the space below.</summary>
    public static Grid Page(string title, UIElement? actions, UIElement body, UIElement? before = null, FrameworkElement? after = null)
    {
        var page = new Grid { Margin = new Thickness(20, 12, 20, 16) };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10), MinHeight = 36 };
        if (actions is not null)
        {
            DockPanel.SetDock(actions, Dock.Right);
            top.Children.Add(actions);
        }
        var name = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (before is not null) name.Children.Add(before);
        name.Children.Add(new TextBlock { Text = title, Style = Style("Title"), VerticalAlignment = VerticalAlignment.Center });
        if (after is not null)
        {
            after.Margin = new Thickness(14, 2, 0, 0);
            name.Children.Add(after);
        }
        top.Children.Add(name);
        Grid.SetRow(body, 1);
        page.Children.Add(top);
        page.Children.Add(body);
        return page;
    }

    /// <summary>Reads the form, then saves away from the screen. Mistakes found in either step appear in the message.</summary>
    public static async Task Submit(FrameworkElement screen, Message message, Func<Action> read, Action done)
    {
        Action work;
        try { work = read(); }
        catch (BillingException problem) { message.Error(problem.Message); return; }
        await Run(screen, message, work, done);
    }
}
