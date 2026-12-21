using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Billing.Core;
using Billing.Data;

namespace Billing.App;

/// <summary>A page that may hold work that is not saved yet.</summary>
public interface IUnsaved
{
    bool HasUnsavedWork { get; }
}

/// <summary>A page that needs the width the rail would take on a small screen.</summary>
public interface IWide;

/// <summary>The frame around every page after signing in: the rail on the left, the search bar on top, and short notices.</summary>
public sealed class HomeView : UserControl
{
    private const double Open_ = 208, Closed = 58, Item = 38;
    private readonly MainWindow window;
    private readonly List<(string Name, RadioButton Button, Func<FrameworkElement> Page)> tabs = [];
    private readonly StackPanel items = new();
    private readonly TranslateTransform mark = new();
    private readonly ContentControl body = new() { Focusable = false };
    private readonly Grid rail = new() { Background = Ui.Brush("Navy"), ClipToBounds = true };
    private readonly Image logo = new() { Source = Picture("logo.png"), Height = 116, Margin = new Thickness(0, 8, 0, 2) }, emblem = new() { Source = Picture("emblem.png"), Height = 38, Margin = new Thickness(0, 12, 0, 10) };
    private readonly List<FrameworkElement> words = []; // hidden while the rail is narrow
    private readonly StackPanel notices = new() { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 22, 20) };
    private readonly SuggestBox search;
    private string? current;
    private bool moving, narrow;
    private bool? chosen; // what the user decided about the rail, if anything

    public Session Session { get; }

    public HomeView(MainWindow window, Session session)
    {
        (this.window, Session) = (window, session);
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(emblem, BitmapScalingMode.HighQuality);
        AutomationProperties.SetName(logo, "Logo");
        // The picture has its own blue ground. It fades into the rail instead of ending in a square.
        emblem.OpacityMask = new RadialGradientBrush(new GradientStopCollection { new(Colors.Black, 0), new(Colors.Black, 0.72), new(Colors.Transparent, 1) });

        if (session.Role.Allows(Permission.ViewReports)) AddTab("Dashboard", Glyph.Home, () => new DashboardPage(this));
        AddTab("Invoices", Glyph.Invoice, () => new InvoicesPage(this));
        AddTab("Customers", Glyph.Customers, () => new CustomersPage(this));
        AddTab("Items", Glyph.Services, () => new ItemsPage(this));
        if (session.Role.Allows(Permission.ViewReports)) AddTab("Reports", Glyph.Reports, () => new ReportsPage(this));
        if (session.Role.Allows(Permission.Administer)) AddTab("Settings", Glyph.Settings, () => new SettingsPage(this, window));

        search = new SuggestBox("Search", Find, compact: true) { Width = 420, VerticalAlignment = VerticalAlignment.Center };
        var root = new Grid { Background = Ui.Brush("Ground") };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        BuildRail();
        root.Children.Add(rail);
        var main = new DockPanel();
        var bar = TopBar();
        DockPanel.SetDock(bar, Dock.Top);
        main.Children.Add(bar);
        main.Children.Add(body);
        Grid.SetColumn(main, 1);
        root.Children.Add(main);
        Grid.SetColumn(notices, 1);
        root.Children.Add(notices);
        Content = root;

        PreviewKeyDown += OnKey;
        SizeChanged += (_, _) => Fit();
        Open(tabs[0].Name, tabs[0].Page());
    }

    private static BitmapSource Picture(string file) => Brand.Picture(file);

    private void BuildRail()
    {
        rail.Width = Open_;
        var layout = new DockPanel();
        // An angled edge closes the block that carries the logo.
        var edge = new Grid { Height = 12, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var (brush, data) in new[] { ("Steel", "M0,0 L100,0 L50,100 Z"), ("Royal", "M0,0 L100,0 L50,74 Z"), ("Navy", "M0,0 L100,0 L50,40 Z") })
            edge.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Fill = Ui.Brush(brush), Stretch = Stretch.Fill });
        var brand = Ui.Stack(logo, emblem, edge);
        var add = Ui.IconButton(Glyph.Add, "New bill", "Primary", NewInvoice, "New bill, Ctrl+N");
        (add.Margin, add.HorizontalContentAlignment, add.Padding) = (new Thickness(10, 0, 10, 12), HorizontalAlignment.Left, new Thickness(11, 0, 8, 0));
        words.Add((FrameworkElement)((StackPanel)add.Content).Children[1]);
        var top = Session.Role.Allows(Permission.EditInvoices) ? Ui.Stack(brand, add) : brand;
        DockPanel.SetDock(top, Dock.Top);

        Button RailTool(string glyph, string text, Action click)
        {
            var button = Ui.IconButton(glyph, text, "RailButton", click, text);
            button.Padding = new Thickness(20, 0, 8, 0);
            var label = (FrameworkElement)((StackPanel)button.Content).Children[1];
            label.Margin = new Thickness(14, 0, 0, 0);
            words.Add(label);
            return button;
        }
        var bottom = Ui.Stack(new Border { Height = 1, Background = Ui.Brush("NavyLift"), Margin = new Thickness(0, 0, 0, 6) },
            RailTool(Glyph.Menu, "Narrow menu", () => { chosen = !narrow; Fit(); }), RailTool(Glyph.SignOut, "Sign out", SignOut));
        bottom.Margin = new Thickness(0, 0, 0, 10);
        DockPanel.SetDock(bottom, Dock.Bottom);

        var selected = new Grid { Height = Item, VerticalAlignment = VerticalAlignment.Top, RenderTransform = mark, IsHitTestVisible = false };
        selected.Children.Add(new Rectangle_("NavyLift", double.NaN));
        selected.Children.Add(new Rectangle_("Gold", 3));
        var list = new Grid { VerticalAlignment = VerticalAlignment.Top };
        list.Children.Add(selected);
        list.Children.Add(items);
        layout.Children.Add(top);
        layout.Children.Add(bottom);
        layout.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = list });
        rail.Children.Add(layout);
    }

    private sealed class Rectangle_ : Border
    {
        public Rectangle_(string brush, double width) => (Background, Width, HorizontalAlignment) = (Ui.Brush(brush), width, double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left);
    }

    private Border TopBar()
    {
        var bar = new DockPanel { Margin = new Thickness(20, 0, 20, 0) };
        // Cut short with "…" on a narrow window, so it never runs under the key hint.
        var hint = new DockPanel { IsHitTestVisible = false, Margin = new Thickness(10, 0, 40, 0), Children = { Ui.Icon(Glyph.Search, 14, "InkSoft"), new TextBlock { Text = "Search invoices, customers and items", Style = Ui.Style("Small"), FontSize = 13, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } } };
        var key = new Border { BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(1), Padding = new Thickness(6, 0, 6, 1), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), IsHitTestVisible = false, Child = new TextBlock { Text = "/", Style = Ui.Style("Small") } };
        search.Box.Background = Ui.Brush("Surface");
        search.Box.BorderBrush = Ui.Brush("LineMid");
        search.Box.Padding = new Thickness(9, 0, 30, 0);
        void Hint() => hint.Visibility = key.Visibility = search.Text.Length == 0 && !search.Box.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
        search.Box.TextChanged += (_, _) => Hint();
        search.Box.GotKeyboardFocus += (_, _) => Hint();
        search.Box.LostKeyboardFocus += (_, _) => Hint();
        search.Chosen += found => { search.Text = ""; ((Action)found)(); };
        search.Box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || search.Text.Trim().Length == 0) return;
            var text = search.Text.Trim();
            search.Text = "";
            Open("Invoices", new InvoicesPage(this, text: text));
        };
        var find = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        find.Children.Add(search);
        find.Children.Add(hint);
        find.Children.Add(key);

        var company = new TextBlock { Text = new CompanyStore(App.Db).Get().Name, Style = Ui.Style("Small"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var divider = Ui.Icon(Glyph.Next, 9, "InkSoft");
        divider.Margin = new Thickness(9, 1, 9, 0);
        var trail = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 22, 0), Children = { company, divider, crumb } };
        AutomationProperties.SetName(trail, "Where you are");
        DockPanel.SetDock(trail, Dock.Left);

        var day = new TextBlock { Text = App.Db.Today.ToString("dddd, d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-IN")), Style = Ui.Style("Strong"), FontSize = 13, TextAlignment = TextAlignment.Right };
        var status = Ui.Stack(day, backup);
        ShowBackup();
        status.VerticalAlignment = VerticalAlignment.Center;
        status.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(status, Dock.Right);
        var account = Account();
        var bell = Bell();
        DockPanel.SetDock(account, Dock.Right);
        DockPanel.SetDock(bell, Dock.Right);
        bar.Children.Add(account);
        bar.Children.Add(bell);
        bar.Children.Add(status);
        bar.Children.Add(trail);
        bar.Children.Add(find);
        // On a small window the date gives way and the search box narrows. The backup status always stays.
        bar.SizeChanged += (_, e) =>
        {
            day.Visibility = e.NewSize.Width < 1130 ? Visibility.Collapsed : Visibility.Visible;
            search.Width = Math.Clamp(e.NewSize.Width - 790, 220, 420);
        };
        return new Border { Height = 50, Background = Brushes.White, BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
    }

    private readonly TextBlock crumb = new() { Style = Ui.Style("Strong"), FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border badge = new() { Background = Ui.Brush("ErrorInk"), MinWidth = 16, Height = 16, Padding = new Thickness(4, 0, 4, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0), IsHitTestVisible = false };
    private readonly TextBlock badgeText = new() { Foreground = Brushes.White, FontSize = 10.5, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private Attention attention = new(0, 0, 0, 0, 0);
    private Button bell = null!;

    /// <summary>A menu below a button in the top bar. It slides open, unless Windows animations are off.</summary>
    private static (Popup Popup, StackPanel Body) Menu(Button owner, double width)
    {
        var body = new StackPanel();
        var frame = new Border
        {
            Width = width, Background = Brushes.White, BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(1), Margin = new Thickness(8, 0, 8, 10), Child = body,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.16, Direction = 270 },
        };
        var top = new Border { Height = 2, Background = Ui.Brush("Gold"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 0, 8, 0) };
        var popup = new Popup { PlacementTarget = owner, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, Child = new Grid { Children = { frame, top } },
            PopupAnimation = Motion.Enabled ? PopupAnimation.Slide : PopupAnimation.None, VerticalOffset = 4 };
        popup.Opened += (_, _) => popup.HorizontalOffset = owner.ActualWidth - width - 8;
        return (popup, body);
    }

    private static Button MenuItem(string glyph, string text, string? detail, string brush, Action click)
    {
        var icon = Ui.Icon(glyph, 15, brush);
        icon.Margin = new Thickness(0, 1, 12, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        var words = Ui.Stack(new TextBlock { Text = text, Style = Ui.Style("Strong"), FontWeight = detail is null ? FontWeights.Normal : FontWeights.SemiBold });
        if (detail is not null) words.Children.Add(new TextBlock { Text = detail, Style = Ui.Style("Small"), TextWrapping = TextWrapping.Wrap });
        var button = new Button { Style = Ui.Style("RowButton"), Padding = new Thickness(16, 9, 16, 9), HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = new DockPanel { Children = { icon, words } } };
        AutomationProperties.SetName(button, detail is null ? text : $"{text}, {detail}");
        button.Click += (_, _) => click();
        return button;
    }

    private Button Bell()
    {
        badge.Child = badgeText;
        bell = new Button { Style = Ui.Style("Quiet"), Padding = new Thickness(0), Width = 42, Height = 40, Content = new Grid { Width = 42, Height = 40, Children = { Ui.Icon(Glyph.Ringer, 17), badge } } };
        ((FrameworkElement)((Grid)bell.Content).Children[0]).HorizontalAlignment = HorizontalAlignment.Center;
        var (popup, body) = Menu(bell, 340);
        bell.Click += (_, _) =>
        {
            RefreshAlerts();
            body.Children.Clear();
            body.Children.Add(new TextBlock { Text = "Needs attention", Style = Ui.Style("Heading"), Margin = new Thickness(16, 14, 16, 8) });
            void Item(string glyph, string brush, string text, string detail, InvoiceView view) =>
                body.Children.Add(MenuItem(glyph, text, detail, brush, () => { popup.IsOpen = false; Open("Invoices", new InvoicesPage(this, view: view)); }));
            var a = attention;
            if (a.Overdue > 0) Item(Glyph.Warning, "ErrorInk", DashboardPage.Count(a.Overdue, "overdue invoice"), $"{Money.Rupees(a.OverdueAmount)} past the due date", InvoiceView.Overdue);
            if (a.DueSoon > 0) Item(Glyph.Clock, "WarnInk", $"{DashboardPage.Count(a.DueSoon, "invoice")} due within 7 days", $"{Money.Rupees(a.DueSoonAmount)} falls due by {Ui.Date(App.Db.Today.AddDays(7))}", InvoiceView.Due);
            if (a.Drafts > 0) Item(Glyph.Edit, "InkSoft", $"{DashboardPage.Count(a.Drafts, "draft")} waiting", "Not numbered yet. Finish or discard them.", InvoiceView.Draft);
            if (a.Count == 0)
            {
                var calm = MenuItem(Glyph.Done, "Nothing needs attention", "No invoice is overdue or due this week, and no drafts are waiting.", "SuccessInk", () => popup.IsOpen = false);
                body.Children.Add(calm);
            }
            body.Children.Add(new Border { Height = 8 });
            popup.IsOpen = true;
        };
        RefreshAlerts();
        return bell;
    }

    /// <summary>Counts again what needs attention. Called when a page opens and after a payment.</summary>
    public void RefreshAlerts()
    {
        try { attention = new Insights(App.Db).Attention(Session); }
        catch (BillingException) { return; }
        badge.Visibility = attention.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        badgeText.Text = attention.Count.ToString();
        bell.ToolTip = attention.Count == 0 ? "Alerts: nothing needs attention" : $"Alerts: {attention.Count} need attention";
        AutomationProperties.SetName(bell, attention.Count == 0 ? "Alerts, none" : $"Alerts, {attention.Count}");
    }

    private Button Account()
    {
        var initials = new Notch { Background = Ui.Brush("Navy"), Cut = 7, Width = 32, Height = 32, Child = new TextBlock { Text = Ui.Initials(Session.DisplayName), Foreground = Ui.Brush("Gold"), FontWeight = FontWeights.SemiBold, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var chevron = Ui.Icon(Glyph.Down, 10, "InkSoft");
        chevron.Margin = new Thickness(7, 2, 2, 0);
        var account = new Button { Style = Ui.Style("Quiet"), Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(4, 0, 0, 0), ToolTip = "Your account", Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { initials, chevron } } };
        AutomationProperties.SetName(account, Session.DisplayName);
        var (popup, body) = Menu(account, 250);
        body.Children.Add(Ui.Stack(new TextBlock { Text = Session.DisplayName, Style = Ui.Style("Strong"), FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis }, new TextBlock { Text = UsersView.Access(Session.Role), Style = Ui.Style("Small") }));
        ((FrameworkElement)body.Children[0]).Margin = new Thickness(16, 14, 16, 10);
        body.Children.Add(new Border { Height = 1, Background = Ui.Brush("LineSoft") });
        body.Children.Add(MenuItem(Glyph.Person, "Change password", null, "InkSoft", () => { popup.IsOpen = false; ChangePassword(); }));
        body.Children.Add(MenuItem(Glyph.Ban, "Security and account", null, "InkSoft", () =>
        {
            popup.IsOpen = false;
            if (Session.Role.Allows(Permission.Administer)) Open("Settings", new SettingsPage(this, window, security: true));
            else Open(current ?? "Dashboard", (FrameworkElement)Ui.Page("Security and account", null, Ui.Sheet(new ScrollViewer { Content = new SecurityView(this), Padding = new Thickness(24, 4, 24, 20) })));
        }));
        if (Session.Role.Allows(Permission.Administer)) body.Children.Add(MenuItem(Glyph.Settings, "Settings", null, "InkSoft", () => { popup.IsOpen = false; Open("Settings", new SettingsPage(this, window)); }));
        body.Children.Add(MenuItem(Glyph.SignOut, "Sign out", null, "InkSoft", () => { popup.IsOpen = false; SignOut(); }));
        body.Children.Add(new Border { Height = 6 });
        account.Click += (_, _) => popup.IsOpen = true;
        return account;
    }

    private void SignOut() { if (MayLeave()) window.ShowLogin(); }

    private readonly TextBlock backup = new() { Style = Ui.Style("Small"), TextAlignment = TextAlignment.Right };
    public void ShowBackup() => backup.Text = LastBackup() is { } time ? $"Last backup {time}" : "No backup yet";

    internal static string? LastBackup()
    {
        var folder = new DirectoryInfo(App.Db.Paths.Backups);
        var last = folder.Exists ? folder.EnumerateFiles("*.skbackup").Max(x => (DateTime?)x.LastWriteTime) : null;
        return last is { } time ? $"{(time.Date == DateTime.Today ? "today" : time.ToString("d MMM"))}, {time:HH:mm}" : null;
    }

    private IEnumerable<(object, string, string)> Find(string text)
    {
        var invoices = new Invoices(App.Db).Search(Session, new InvoiceFilter(text, Limit: text.Length == 0 ? 5 : 7));
        foreach (var x in invoices) yield return ((Action)(() => Open("Invoices", new InvoicePage(this, x.Id))), $"{x.Number ?? "Draft"}  {x.CustomerName}", $"Invoice, {Ui.Date(x.Date)}, {Money.Rupees(x.Total)}, {InvoicesPage.Show(x.Status, x.PaymentState).ToLowerInvariant()}");
        if (text.Length == 0) yield break;
        foreach (var x in new Customers(App.Db).Search(Session, text, limit: 5)) yield return ((Action)(() => Open("Customers", new CustomersPage(this, x.Id))), x.Name, $"Customer  {x.Phone}");
        foreach (var x in new Catalogue(App.Db).Search(Session, text, limit: 4)) yield return ((Action)(() => Open("Items", new ItemsPage(this, x.Name))), x.Name, $"Item, ₹{Money.Show(x.Rate)} for each {x.Unit}");
    }

    private void AddTab(string name, string glyph, Func<FrameworkElement> page)
    {
        var label = new TextBlock { Text = name, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        words.Add(label);
        var tab = new RadioButton { Style = Ui.Style("RailItem"), GroupName = "Main", ToolTip = $"{name}, Alt+{tabs.Count + 1}", Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(glyph, 17), label } } };
        AutomationProperties.SetName(tab, name);
        tabs.Add((name, tab, page));
        items.Children.Add(tab);
        // A click on the tab already open goes back to its first page.
        tab.Click += (_, _) => { if (!moving && current == name) Open(name, page()); };
        // Opened after the click has finished, because it may have to ask a question first.
        tab.Checked += (_, _) => { if (!moving) Dispatcher.BeginInvoke(() => Open(name, page())); };
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var typing = e.OriginalSource is TextBox or PasswordBox;
        var number = key is >= Key.D1 and <= Key.D9 ? key - Key.D1 : -1;
        if (key == Key.N && Keyboard.Modifiers == ModifierKeys.Control && Session.Role.Allows(Permission.EditInvoices)) NewInvoice();
        else if (Keyboard.Modifiers == ModifierKeys.Alt && number >= 0 && number < tabs.Count) Open(tabs[number].Name, tabs[number].Page());
        else if ((key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) || (key is Key.Oem2 or Key.Divide && Keyboard.Modifiers == ModifierKeys.None && !typing)) search.Box.Focus();
        else return;
        e.Handled = true;
    }

    /// <summary>The rail narrows by itself when the page needs the space, unless the user has decided.</summary>
    private void Fit()
    {
        var small = chosen ?? ActualWidth < (body.Content is IWide ? 1420 : 1180);
        if (small == narrow || ActualWidth == 0) return;
        narrow = small;
        foreach (var word in words) word.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
        Pictures();
        Motion.Animate(rail, WidthProperty, small ? Open_ : Closed, small ? Closed : Open_, 180);
    }

    private void Pictures() => (logo.Visibility, emblem.Visibility) = narrow ? (Visibility.Collapsed, Visibility.Visible) : (Visibility.Visible, Visibility.Collapsed);

    public void NewInvoice() => Open("Invoices", new InvoiceEditor(this));
    public void ShowInvoice(long id, string notice, bool print = false)
    {
        var page = new InvoicePage(this, id);
        Open("Invoices", page, leaving: true);
        Notify(notice);
        if (print) Dispatcher.BeginInvoke(page.SaveAndPrint, DispatcherPriority.Background);
    }

    /// <param name="leaving">The current page has finished its work, so there is nothing to ask about.</param>
    public void Open(string tab, FrameworkElement page, bool leaving = false)
    {
        var allowed = leaving || MayLeave();
        var index = tabs.FindIndex(x => x.Name == (allowed || current is null ? tab : current));
        moving = true;
        tabs[index].Button.IsChecked = true;
        moving = false;
        if (!allowed) return;
        Motion.Animate(mark, TranslateTransform.YProperty, mark.Y, index * Item, 200);
        var deeper = current == tab && page is InvoicePage or InvoiceEditor;
        current = tab;
        crumb.Text = tab;
        body.Content = page;
        RefreshAlerts();
        Pictures();
        Fit();
        Motion.Enter(page, deeper ? 18 : 0, deeper ? 0 : 8);
    }

    public bool MayLeave() => body.Content is not IUnsaved { HasUnsavedWork: true }
        || Dialog.Confirm("This invoice has not been saved. Leave it and lose what you typed?", "Invoice not saved", "Leave without saving", "Keep editing");

    /// <summary>Says what was done. It goes away by itself.</summary>
    public void Notify(string text, bool error = false, (string Name, Action Run)? action = null)
    {
        var words = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Polite);
        var notice = new Notch { Background = Ui.Brush("Navy"), Cut = 10, Margin = new Thickness(0, 8, 0, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 11, 24, 12), Children = { Ui.Icon(error ? Glyph.Warning : Glyph.Done, 15, "Gold"), words } } };
        if (action is { } offer)
        {
            var button = Ui.Button(offer.Name, "Link", offer.Run);
            (button.Foreground, button.Margin, button.FocusVisualStyle) = (Ui.Brush("Gold"), new Thickness(18, 0, 0, 0), Ui.Style("FocusRingInside"));
            ((Panel)notice.Child).Children.Add(button);
        }
        while (notices.Children.Count > 2) notices.Children.RemoveAt(0);
        notices.Children.Add(notice);
        Motion.Enter(notice, 40);
        (System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(words))?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(error || action is not null ? 10 : 5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Motion.Animate(notice, OpacityProperty, 1, 0, 150, () => notices.Children.Remove(notice));
        };
        timer.Start();
    }

    private void ChangePassword()
    {
        var (old, first, second) = (new PasswordField { Label = "Current password" }, new PasswordField { Label = "New password, at least 8 characters" }, new PasswordField { Label = "New password again" });
        if (Dialog.Show("Change your password", "Change password", [old, first, second], () =>
        {
            if (first.Password != second.Password) throw new BillingException("The two new passwords are different.");
            var (before, after) = (old.Password, first.Password);
            return () => new Users(App.Db, App.Messenger).SetPassword(Session, Session.UserId, before, after);
        }, 440)) Notify("Your password is changed");
    }
}
