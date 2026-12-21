using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Billing.Core;

namespace Billing.App;

/// <summary>A labelled text box. The label is also what a screen reader announces.</summary>
public sealed class TextField : StackPanel
{
    private readonly TextBlock label = new() { Style = Ui.Style("FieldLabel") };
    public TextBox Box { get; } = new();

    public TextField()
    {
        Margin = new Thickness(0, 0, 0, 13);
        Children.Add(label);
        Children.Add(Box);
        AutomationProperties.SetLabeledBy(Box, label);
    }

    public string Label { get => label.Text; set => label.Text = value; }
    public string Text { get => Box.Text; set => Box.Text = value; }
    public int MaxLength { get => Box.MaxLength; set => Box.MaxLength = value; }

    public bool Multiline
    {
        set
        {
            Box.AcceptsReturn = value;
            Box.TextWrapping = TextWrapping.Wrap;
            Box.Height = 76;
            Box.Padding = new Thickness(7, 6, 7, 5);
            Box.VerticalContentAlignment = VerticalAlignment.Top;
            Box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
    }

    public void FocusBox() { Box.Focus(); Box.SelectAll(); }
}

/// <summary>A labelled password box with a button to show the password, and a warning while Caps Lock is on.</summary>
public sealed class PasswordField : StackPanel
{
    private readonly TextBlock label = new() { Style = Ui.Style("FieldLabel") };
    private readonly TextBlock caps = new() { Text = "Caps Lock is on", FontSize = 13, Foreground = Ui.Brush("InkSoft"), Margin = new Thickness(0, 5, 0, 0), Visibility = Visibility.Collapsed };
    private readonly PasswordBox hidden = new() { Padding = new Thickness(8, 0, 62, 0) };
    private readonly TextBox shown = new() { Padding = new Thickness(8, 0, 62, 0), Visibility = Visibility.Collapsed };
    private readonly ToggleButton toggle = new() { Content = "Show", Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right, Foreground = Ui.Brush("Royal"), FontSize = 13, FocusVisualStyle = Ui.Style("FocusRing"), Margin = new Thickness(0, 4, 4, 4) };

    public PasswordField()
    {
        Margin = new Thickness(0, 0, 0, 13);
        var template = new ControlTemplate(typeof(ToggleButton)) { VisualTree = new FrameworkElementFactory(typeof(Border)) };
        template.VisualTree.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        template.VisualTree.SetValue(Border.PaddingProperty, new Thickness(9, 0, 9, 0));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        template.VisualTree.AppendChild(content);
        toggle.Template = template;

        var boxes = new Grid();
        boxes.Children.Add(hidden);
        boxes.Children.Add(shown);
        boxes.Children.Add(toggle);
        Children.Add(label);
        Children.Add(boxes);
        Children.Add(caps);
        AutomationProperties.SetLabeledBy(hidden, label);
        AutomationProperties.SetLabeledBy(shown, label);
        AutomationProperties.SetName(toggle, "Show password");
        toggle.Click += (_, _) => Reveal(toggle.IsChecked == true);
        PreviewKeyDown += (_, _) => ShowCapsLock();
        PreviewKeyUp += (_, _) => ShowCapsLock();
        IsKeyboardFocusWithinChanged += (_, _) => ShowCapsLock();
    }

    public string Label { get => label.Text; set => label.Text = value; }
    public string Password => toggle.IsChecked == true ? shown.Text : hidden.Password;

    public void Clear() { shown.Clear(); hidden.Clear(); }
    public void FocusBox() => Current.Focus();

    private Control Current => toggle.IsChecked == true ? shown : hidden;

    private void Reveal(bool show)
    {
        if (show) shown.Text = hidden.Password; else hidden.Password = shown.Text;
        shown.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        hidden.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        toggle.Content = show ? "Hide" : "Show";
        if (show) shown.CaretIndex = shown.Text.Length;
        Current.Focus();
    }

    private void ShowCapsLock() =>
        caps.Visibility = IsKeyboardFocusWithin && Keyboard.IsKeyToggled(Key.CapsLock) ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>A labelled list of Indian states.</summary>
public sealed class StateField : StackPanel
{
    private sealed record State(string Code, string Name)
    {
        public override string ToString() => Name; // shown in the list and read out by screen readers
    }

    private readonly TextBlock label = new() { Text = "State", Style = Ui.Style("FieldLabel") };
    private readonly ComboBox list = new() { SelectedValuePath = "Code", ItemsSource = Gst.States.Select(x => new State(x.Key, x.Value)).OrderBy(x => x.Name).ToList(), SelectedValue = "33" };

    public StateField()
    {
        Margin = new Thickness(0, 0, 0, 13);
        Children.Add(label);
        Children.Add(list);
        AutomationProperties.SetLabeledBy(list, label);
    }

    public string Label { set => label.Text = value; }
    public string Code { get => (string)list.SelectedValue; set => list.SelectedValue = value; }
    public event SelectionChangedEventHandler Changed { add => list.SelectionChanged += value; remove => list.SelectionChanged -= value; }
}

/// <summary>One line of feedback. It takes no space while empty and is announced by screen readers when it changes.</summary>
public sealed class Message : Border
{
    private readonly TextBlock text = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };

    public Message()
    {
        Child = text;
        Padding = new Thickness(12, 9, 12, 10);
        Margin = new Thickness(0, 0, 0, 13);
        BorderThickness = new Thickness(3, 0, 0, 0);
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Assertive);
    }

    public void Clear() => Visibility = Visibility.Collapsed;
    public void Error(string message) => Display(message, "ErrorInk", "ErrorFill");
    public void Success(string message) => Display(message, "SuccessInk", "SuccessFill");

    private void Display(string message, string ink, string fill)
    {
        text.Text = message;
        text.Foreground = BorderBrush = Ui.Brush(ink);
        Background = Ui.Brush(fill);
        Visibility = Visibility.Visible;
        (UIElementAutomationPeer.FromElement(text) ?? UIElementAutomationPeer.CreatePeerForElement(text))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        BringIntoView();
    }
}

public static partial class Ui
{
    public static Style Style(string key) => (Style)Application.Current.FindResource(key);
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    /// <summary>Runs slow work away from the screen. The screen cannot be used meanwhile, and known problems appear in the message.</summary>
    public static async Task Run(FrameworkElement screen, Message message, Action work, Action done)
    {
        message.Clear();
        screen.IsEnabled = false;
        screen.Cursor = Cursors.Wait;
        BillingException? problem = null;
        try { await Task.Run(work); }
        catch (BillingException e) { problem = e; }
        finally
        {
            screen.IsEnabled = true;
            screen.Cursor = null;
        }
        if (problem is null) done(); else message.Error(problem.Message);
    }
}
