using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Billing.App;

/// <summary>A rectangle with its lower right corner cut off, like a notched sheet. The company's shape in this program.</summary>
public sealed class Notch : Decorator
{
    public static readonly DependencyProperty BackgroundProperty = Register<Brush?>(nameof(Background), null), BorderBrushProperty = Register<Brush?>(nameof(BorderBrush), null), CutProperty = Register(nameof(Cut), 9d);
    /// <summary>Lets a button style choose its corner.</summary>
    public static readonly DependencyProperty CornerProperty = DependencyProperty.RegisterAttached("Corner", typeof(double), typeof(Notch), new PropertyMetadata(0d));
    public static double GetCorner(DependencyObject element) => (double)element.GetValue(CornerProperty);
    public static void SetCorner(DependencyObject element, double value) => element.SetValue(CornerProperty, value);

    private static DependencyProperty Register<T>(string name, T value) => DependencyProperty.Register(name, typeof(T), typeof(Notch), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush? Background { get => (Brush?)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public Brush? BorderBrush { get => (Brush?)GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }
    public double Cut { get => (double)GetValue(CutProperty); set => SetValue(CutProperty, value); }

    protected override void OnRender(DrawingContext context)
    {
        var half = BorderBrush is null ? 0 : 0.5;
        var (w, h) = (ActualWidth - half, ActualHeight - half);
        if (w <= half || h <= half) return;
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(half, half), true, true);
            g.PolyLineTo([new(w, half), new(w, h - Cut), new(w - Cut, h), new(half, h)], true, false);
        }
        context.DrawGeometry(Background, BorderBrush is null ? null : new Pen(BorderBrush, 1), shape);
    }
}

/// <summary>All movement in the program. Nothing moves when animations are turned off in Windows.</summary>
public static class Motion
{
    public static bool Enabled => SystemParameters.ClientAreaAnimation;
    public static readonly IEasingFunction Settle = new CubicEase { EasingMode = EasingMode.EaseOut };

    public static void Animate(IAnimatable target, DependencyProperty property, double from, double to, int milliseconds, Action? done = null)
    {
        if (!Enabled)
        {
            target.BeginAnimation(property, null);
            ((DependencyObject)target).SetValue(property, to);
            done?.Invoke();
            return;
        }
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = Settle };
        if (done is not null) animation.Completed += (_, _) => done();
        target.BeginAnimation(property, animation);
    }

    /// <summary>The element arrives from a short distance, showing where it belongs.</summary>
    public static void Enter(FrameworkElement element, double x = 0, double y = 0, int milliseconds = 200)
    {
        if (!Enabled) return;
        var move = new TranslateTransform();
        element.RenderTransform = move;
        Animate(element, UIElement.OpacityProperty, 0, 1, milliseconds);
        if (x != 0) Animate(move, TranslateTransform.XProperty, x, 0, milliseconds);
        if (y != 0) Animate(move, TranslateTransform.YProperty, y, 0, milliseconds);
    }

    /// <summary>Opens or closes a panel, so that what is below is seen to move.</summary>
    public static void Unfold(FrameworkElement panel, bool open)
    {
        if (!Enabled)
        {
            panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        panel.BeginAnimation(FrameworkElement.HeightProperty, null);
        panel.Visibility = Visibility.Visible;
        panel.Measure(new Size(((FrameworkElement)panel.Parent).ActualWidth is > 0 and var width ? width : double.PositiveInfinity, double.PositiveInfinity));
        var full = panel.DesiredSize.Height - panel.Margin.Top - panel.Margin.Bottom;
        panel.ClipToBounds = true;
        Animate(panel, FrameworkElement.HeightProperty, open ? 0 : full, open ? full : 0, 170, () =>
        {
            panel.BeginAnimation(FrameworkElement.HeightProperty, null);
            if (!open) panel.Visibility = Visibility.Collapsed;
        });
    }
}

/// <summary>Icons from the Windows icon font, named by what they mean here.</summary>
public static class Glyph
{
    public const string Home = "\uE80F", Invoice = "\uE8A5", Customers = "\uE716", Services = "\uE90F", Reports = "\uE9D2", Settings = "\uE713", Add = "\uE710", Search = "\uE721", Print = "\uE749",
        Pdf = "\uEA90", Payment = "\uE8C7", Edit = "\uE70F", Copy = "\uE8C8", Delete = "\uE74D", Close = "\uE711", Calendar = "\uE787", Save = "\uE74E", Phone = "\uE717", Mail = "\uE715", Place = "\uE707",
        Menu = "\uE700", SignOut = "\uF3B1", Back = "\uE72B", Next = "\uE76C", Previous = "\uE76B", Up = "\uE70E", Down = "\uE70D", View = "\uE890", Warning = "\uE7BA", Done = "\uE73E", Person = "\uE77B",
        Export = "\uEDE1", Calculator = "\uE8EF", Completed = "\uE930", Clock = "\uE823", Ringer = "\uEA8F", Ruler = "\uED5E", Ban = "\uE733", Note = "\uE70B";
}

/// <summary>Icons are for the eye only. Screen readers hear the name of the button instead.</summary>
public sealed class IconText : TextBlock
{
    protected override System.Windows.Automation.Peers.AutomationPeer? OnCreateAutomationPeer() => null;
}

public static partial class Ui
{
    public static TextBlock Icon(string glyph, double size = 15, string? brush = null)
    {
        var icon = new IconText { Text = glyph, Style = Style("Icon"), FontSize = size };
        if (brush is not null) icon.Foreground = Brush(brush);
        return icon;
    }

    /// <summary>A button with an icon. The words are also its name for screen readers.</summary>
    public static Button IconButton(string glyph, string text, string style, Action click, string? keys = null)
    {
        var words = new StackPanel { Orientation = Orientation.Horizontal };
        words.Children.Add(Icon(glyph));
        words.Children.Add(new TextBlock { Text = text, Margin = new Thickness(8, 0, 1, 0), VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = words, Style = Style(style), VerticalAlignment = VerticalAlignment.Center };
        if (keys is not null) button.ToolTip = keys;
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A button showing only an icon. Its meaning appears as a tip.</summary>
    public static Button Tool(string glyph, string name, Action click)
    {
        var button = new Button { Content = Icon(glyph, 14), Style = Style("Quiet"), ToolTip = name, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The state of a record, as words on a notched tag.</summary>
    public static Notch Tag(string state, string? words = null)
    {
        var (ink, fill) = state switch
        {
            "Paid" or "Active" => ("SuccessInk", "SuccessFill"), "Overdue" => ("ErrorInk", "ErrorFill"), "Part paid" => ("WarnInk", "WarnFill"), "Unpaid" => ("RoyalDark", "Wash"), _ => ("InkSoft", "Ground"),
        };
        return new Notch
        {
            Background = Brush(fill), Cut = 6, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = words ?? state, Foreground = Brush(ink), FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 2, 12, 3) },
        };
    }

    /// <summary>One sheet. Its zones are divided by lines, not by gaps.</summary>
    public static Border Sheet(UIElement child) => new() { Background = Brushes.White, BorderBrush = Brush("LineMid"), BorderThickness = new Thickness(1), Child = child, SnapsToDevicePixels = true };

    /// <summary>A zone of a sheet with its heading.</summary>
    public static DockPanel Zone(string heading, UIElement? action, UIElement body, Thickness? padding = null)
    {
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10), MinHeight = 26 };
        if (action is not null) { DockPanel.SetDock(action, Dock.Right); top.Children.Add(action); }
        top.Children.Add(new TextBlock { Text = heading, Style = Style("Heading"), VerticalAlignment = VerticalAlignment.Center });
        var zone = new DockPanel { Margin = padding ?? new Thickness(18, 13, 18, 16) };
        DockPanel.SetDock(top, Dock.Top);
        zone.Children.Add(top);
        zone.Children.Add(body);
        return zone;
    }

    /// <summary>A title block, as on an engineering drawing: rows of ruled cells. Every row has its own widths.</summary>
    public static Border TitleBlock(params (double Weight, FrameworkElement Content)[][] rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows)
        {
            var grid = new Grid();
            foreach (var (weight, content) in row)
            {
                var cell = new ContentControl { Style = Style("Cell"), Content = content };
                Grid.SetColumn(cell, grid.ColumnDefinitions.Count);
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star), MinWidth = 60 });
                grid.Children.Add(cell);
            }
            stack.Children.Add(grid);
        }
        return new Border { BorderBrush = Brush("LineMid"), BorderThickness = new Thickness(1, 1, 0, 0), Child = stack, SnapsToDevicePixels = true };
    }

    /// <summary>A fact inside a title block.</summary>
    public static StackPanel Fact(string label, string value, string style = "Strong", string? note = null, string? brush = null)
    {
        var text = new TextBlock { Text = value, Style = Style(style), ToolTip = value.Length > 24 ? value : null };
        if (brush is not null) text.Foreground = Brush(brush);
        var fact = Stack(new TextBlock { Text = label, Style = Style("CellLabel") }, text);
        if (note is not null) fact.Children.Add(new TextBlock { Text = note, Style = Style("Small"), Margin = new Thickness(0, 1, 0, 0) });
        return fact;
    }

    /// <summary>Fits a labelled field into a title block: the label goes inside the cell and the frame disappears.</summary>
    public static T Bare<T>(T field) where T : Panel
    {
        field.Margin = new Thickness(0);
        void Strip(UIElement element)
        {
            switch (element)
            {
                case TextBlock label: label.Style = Style("CellLabel"); break;
                case TextBox box: box.Style = Style("Bare"); box.Padding = new Thickness(-2, 0, box.Padding.Right > 20 ? 24 : 0, 0); break;
                case ComboBox list: list.Style = Style("BareList"); break;
                case Panel panel: foreach (UIElement child in panel.Children) Strip(child); break;
            }
        }
        foreach (UIElement child in field.Children) Strip(child);
        return field;
    }

    /// <summary>A search field inside a title block, with its sign at the right.</summary>
    public static Grid Find(TextField field)
    {
        var sign = Icon(Glyph.Search, 15, "InkSoft");
        (sign.HorizontalAlignment, sign.IsHitTestVisible) = (HorizontalAlignment.Right, false);
        Bare(field).Box.Margin = new Thickness(0, 0, 24, 0);
        return new Grid { Children = { field, sign } };
    }

    public static string Initials(string name) => string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(x => char.ToUpperInvariant(x[0])));

    /// <summary>Short money for charts: 12,500 is 12.5k, 1,05,000 is 1.05 L and 1,20,00,000 is 1.2 Cr.</summary>
    public static string Short(decimal amount)
    {
        var size = Math.Abs(amount);
        static string Part(decimal value, string unit) => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + unit;
        return size >= 10_000_000 ? Part(amount / 10_000_000, " Cr") : size >= 100_000 ? Part(amount / 100_000, " L") : size >= 1000 ? Part(amount / 1000, "k") : Part(amount, "");
    }
}

/// <summary>An either-or choice with all its options in view.</summary>
public sealed class Segments : StackPanel
{
    private readonly List<(object? Value, RadioButton Button)> options = [];
    public event Action? Changed;

    public Segments(string label, params (object? Value, string Name)[] choices)
    {
        Children.Add(new TextBlock { Text = label, Style = Ui.Style("CellLabel"), Margin = new Thickness(0, 0, 0, 2) });
        var row = new Grid { Margin = new Thickness(0, 0, 2, 0) };
        foreach (var (value, name) in choices)
        {
            var button = new RadioButton { Content = name, Style = Ui.Style("Segment") };
            AutomationProperties.SetName(button, $"{label}: {name}");
            Grid.SetColumn(button, options.Count);
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(button);
            options.Add((value, button));
            button.Checked += (_, _) => Changed?.Invoke();
        }
        options[0].Button.IsChecked = true;
        Children.Add(row);
    }

    public object? Value
    {
        get => options.First(x => x.Button.IsChecked == true).Value;
        set => options.First(x => Equals(x.Value, value)).Button.IsChecked = true;
    }
}
