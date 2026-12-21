using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Billing.App;

/// <summary>A small window for one task, such as adding a customer.</summary>
public static class Dialog
{
    /// <param name="save">Reads the form on the screen and returns the work to do.</param>
    /// <returns>True when the work was done.</returns>
    public static bool Show(string title, string action, IEnumerable<UIElement> content, Func<Action> save, double width = 500, string? safe = null)
    {
        var message = new Message();
        var accept = new Button { Content = action, Style = Ui.Style("Primary"), IsDefault = safe is null, Margin = new Thickness(10, 0, 0, 0), MinWidth = 110 };
        var cancel = new Button { Content = safe ?? "Close", Style = Ui.Style("Secondary"), IsCancel = true, IsDefault = safe is not null };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0), Children = { cancel, accept } };
        var form = Ui.Stack([.. content, message, buttons]);
        form.Margin = new Thickness(22, 18, 22, 20);
        var window = Frame(title, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = form }, width);
        accept.Click += async (_, _) => await Ui.Submit(form, message, save, () => window.DialogResult = true);
        window.Loaded += (_, _) => { if (safe is null) form.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); else cancel.Focus(); };
        return window.ShowDialog() == true;
    }

    /// <summary>A window in the program's own style. The main window is dimmed while it is open.</summary>
    public static Window Frame(string title, UIElement body, double width)
    {
        var close = Ui.Tool(Glyph.Close, "Close this window", () => { });
        (close.Foreground, close.Focusable, close.Margin) = (Ui.Brush("NavyText"), false, new Thickness(0, 0, 8, 0));
        var bar = new DockPanel { Height = 42, Background = Ui.Brush("Navy") };
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        bar.Children.Add(new TextBlock { Text = title, Style = Ui.Style("Heading"), Foreground = Brushes.White, Margin = new Thickness(22, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
        var line = new Border { Height = 2, Background = Ui.Brush("Gold") };
        var layout = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(line, Dock.Top);
        layout.Children.Add(bar);
        layout.Children.Add(line);
        layout.Children.Add(body);
        var owner = Application.Current.MainWindow;
        var window = new Window
        {
            Title = title, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = width, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            MaxHeight = SystemParameters.WorkArea.Height - 20, ShowInTaskbar = false, Background = Brushes.White, FontFamily = new FontFamily("Segoe UI"), UseLayoutRounding = true,
            Content = new Border { BorderBrush = Ui.Brush("Navy"), BorderThickness = new Thickness(1), Child = layout },
        };
        close.Click += (_, _) => window.Close();
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) window.DragMove(); };
        // Forms have a Close button that answers Escape. A window that only shows something closes here.
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) window.Close(); };
        if (owner?.Content is not UIElement behind) return window;
        window.Loaded += (_, _) =>
        {
            owner.Background = Ui.Brush("Navy");
            Motion.Animate(behind, UIElement.OpacityProperty, 1, 0.55, 160);
            Motion.Enter(layout, y: 8, milliseconds: 180);
        };
        window.Closed += (_, _) => Motion.Animate(behind, UIElement.OpacityProperty, 0.55, 1, 130, () => owner.Background = Brushes.White);
        return window;
    }

    /// <summary>Asks before something that cannot be undone. Enter and Escape both choose the safe answer.</summary>
    public static bool Confirm(string question, string title, string yes, string no = "Go back") => Show(title, yes, [Ui.Text(question, below: 18)], () => () => { }, 440, no);
}
