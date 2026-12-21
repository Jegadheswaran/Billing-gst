using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Billing.Core;
using Billing.Data;

namespace Billing.App;

/// <summary>The state of the business for a chosen period, and what is owed today. Every figure opens the records behind it.</summary>
public sealed class DashboardPage : UserControl
{
    private static readonly ControlTemplate Plain = PlainTemplate();
    private static PeriodKind kind = PeriodKind.Month; // kept while the program is open
    private readonly HomeView home;
    private readonly StackPanel content = new();
    private readonly TextBlock described = new() { Style = Ui.Style("Small"), FontSize = 12.5, Margin = new Thickness(1, 0, 0, 10), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DateField first = new("From"), last = new("To");
    private readonly Border custom;
    private readonly Dictionary<string, decimal> shown = [];
    private Span span;
    private int version;

    private sealed record Data(PeriodFigures Period, Ageing Due, IReadOnlyList<DueInvoice> ToCollect, IReadOnlyList<InvoiceRow> Latest);

    public DashboardPage(HomeView home)
    {
        this.home = home;
        span = Span.For(kind == PeriodKind.Custom ? PeriodKind.Month : kind, App.Db.Today);
        if (kind == PeriodKind.Custom) kind = PeriodKind.Month;

        var apply = Ui.Button("Show this period", "Primary", () =>
        {
            try { span = Span.For(PeriodKind.Custom, App.Db.Today, first.Value, last.Value); Load(); }
            catch (BillingException problem) { home.Notify(problem.Message, error: true); }
        });
        apply.Margin = new Thickness(0, 21, 0, 13);
        (first.Width, last.Width) = (150, 150);
        custom = new Border { Visibility = Visibility.Collapsed, Child = Ui.Row(12, first, last, apply) };

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = content, Padding = new Thickness(0, 0, 8, 12) };
        var body = new DockPanel();
        var top = Ui.Stack(custom, described);
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);
        body.Children.Add(scroll);
        Content = Ui.Page("Dashboard", Periods(), body);
        Load();
    }

    private static ControlTemplate PlainTemplate()
    {
        var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        template.Seal();
        return template;
    }

    internal static string Count(long count, string thing) => count == 0 ? $"No {thing}s" : $"{count:N0} {thing}{(count == 1 ? "" : "s")}";

    /// <summary>Two dates in words, without the year when it is this year.</summary>
    private static string Range(DateOnly from, DateOnly to)
    {
        var c = CultureInfo.InvariantCulture;
        var year = App.Db.Today.Year;
        string Day(DateOnly d, bool withMonth = true) => d.ToString(withMonth ? d.Year == year ? "d MMM" : "d MMM yyyy" : "%d", c);
        if (from == to) return Day(from);
        return from.Month == to.Month && from.Year == to.Year ? $"{Day(from, false)} to {Day(to)}" : $"{Day(from)} to {Day(to)}";
    }

    private string PeriodName => kind switch
    {
        PeriodKind.Today => "today", PeriodKind.Week => "this week", PeriodKind.Month => "this month", PeriodKind.Days30 => "last 30 days", PeriodKind.Days90 => "last 90 days",
        PeriodKind.Year => $"FY {FinancialYear.Of(App.Db.Today).Label}", _ => Range(span.From, span.To),
    };

    private FrameworkElement Periods()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        (PeriodKind Kind, string Name)[] choices = [(PeriodKind.Today, "Today"), (PeriodKind.Week, "This week"), (PeriodKind.Month, "This month"), (PeriodKind.Days30, "30 days"),
            (PeriodKind.Days90, "90 days"), (PeriodKind.Year, $"FY {FinancialYear.Of(App.Db.Today).Label}"), (PeriodKind.Custom, "Custom")];
        foreach (var (choice, name) in choices)
        {
            var button = new RadioButton { Content = name, Style = Ui.Style("Segment"), GroupName = "DashboardPeriod", IsChecked = choice == kind, Height = 32, FontSize = 13 };
            AutomationProperties.SetName(button, "Period: " + name);
            button.Checked += (_, _) =>
            {
                kind = choice;
                if (choice == PeriodKind.Custom)
                {
                    (first.Value, last.Value) = (span.From, span.To);
                    Motion.Unfold(custom, true);
                    return;
                }
                if (custom.Visibility == Visibility.Visible) Motion.Unfold(custom, false);
                span = Span.For(choice, App.Db.Today);
                Load();
            };
            row.Children.Add(button);
        }
        return new Border { BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(1), Background = Brushes.White, Child = row, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>The figures are worked out away from the screen. Placeholders show only if that takes a noticeable time.</summary>
    private async void Load()
    {
        var mine = ++version;
        var (session, chosen) = (home.Session, span);
        var slow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        slow.Tick += (_, _) => { slow.Stop(); if (mine == version) Waiting(); };
        slow.Start();
        try
        {
            var data = await Task.Run(() =>
            {
                var insights = new Insights(App.Db);
                var (due, collect) = insights.Owed(session);
                return new Data(insights.Period(session, chosen), due, collect, new Invoices(App.Db).Search(session, new InvoiceFilter(Limit: 7)));
            });
            slow.Stop();
            if (mine != version) return;
            Draw(data);
        }
        catch (BillingException problem)
        {
            slow.Stop();
            content.Opacity = 1;
            home.Notify(problem.Message, error: true);
        }
    }

    private void Waiting()
    {
        if (content.Children.Count > 0) { Motion.Animate(content, OpacityProperty, content.Opacity, 0.45, 120); return; }
        Border Block(double height) => new() { Height = height, Background = Ui.Brush("Ground"), BorderBrush = Ui.Brush("LineSoft"), BorderThickness = new Thickness(1) };
        content.Children.Add(new Tiles(12, w => w >= 1060 ? 4 : 2, [.. Enumerable.Range(0, 4).Select(_ => (1d, (FrameworkElement)Block(176)))]));
        var main = new Tiles(12, w => w >= 1040 ? 2 : 1, (2.1, Block(410)), (1, Block(410)));
        main.Margin = new Thickness(0, 12, 0, 0);
        content.Children.Add(main);
        if (Motion.Enabled)
            content.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0.55, TimeSpan.FromMilliseconds(700)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
    }

    private void Draw(Data data)
    {
        var p = data.Period;
        var compared = p.Before is null ? "" : $", compared with {Range(span.PreviousFrom, span.PreviousTo)}";
        described.Text = $"{Range(span.From, span.To)}{compared}. Drafts and cancelled invoices are not counted.";
        content.BeginAnimation(OpacityProperty, null);
        content.Opacity = 1;
        content.Children.Clear();
        content.Children.Add(Cards(p));
        if (data.Latest.Count == 0)
        {
            var steps = FirstSteps();
            steps.Margin = new Thickness(0, 12, 0, 0);
            content.Children.Add(steps);
            return;
        }

        var main = new Tiles(12, w => w >= 1040 ? 2 : 1, (2.1, ChartPanel(p)), (1, Recent(data.Latest)));
        main.Margin = new Thickness(0, 12, 0, 0);
        content.Children.Add(main);

        var owed = Ui.Sheet(new Zones(820, (1, Ui.Zone("Money due, as of today", null, Due(data.Due, i => Invoices(InvoiceView.Due, age: i)))),
            (1.25, Ui.Zone("Collect first", Ui.Button("All unpaid", "Link", () => Invoices(InvoiceView.Due)), Collect(data.ToCollect)))));
        owed.Margin = new Thickness(0, 12, 0, 0);
        content.Children.Add(owed);
        var work = Ui.Sheet(new Zones(760, (1, Ui.Zone($"Work billed, {PeriodName}", null, Shares(p.Work, "Royal", null))),
            (1, Ui.Zone($"Best customers, {PeriodName}", null, Shares(p.Customers, "Navy", id => home.Open("Customers", new CustomersPage(home, id)))))));
        work.Margin = new Thickness(0, 12, 0, 0);
        content.Children.Add(work);
        Motion.Enter(content, y: 6, milliseconds: 160);
    }

    private void Invoices(InvoiceView view = InvoiceView.All, DateOnly? from = null, DateOnly? to = null, int? age = null) =>
        home.Open("Invoices", new InvoicesPage(home, view: view, from: from, to: to, age: age));

    // ---- Key figures ----

    private Tiles Cards(PeriodFigures p)
    {
        var now = p.Now;
        // The small trends group days as the large chart does, so a year reads as months, not as 260 slivers.
        var trend = p.Trend().Where(x => x.InPeriod || p.Span.Days < 7).ToList();
        var share = now.Billed == 0 ? 0 : p.Settled / now.Billed;
        var paid = Ui.Stack(
            new TextBlock { Text = now.Billed == 0 ? "Nothing billed in this period" : $"{share:0%} of this period's billing collected", Style = Ui.Style("Small"), Margin = new Thickness(0, 6, 0, 8) },
            new Meter((p.Settled, "SuccessInk"), (now.Billed - p.Settled, "Ground")));
        var pending = Ui.Stack(
            new TextBlock { Text = now.Billed == 0 ? "Nothing billed in this period" : "Paid, due, overdue", Style = Ui.Style("Small"), Margin = new Thickness(0, 6, 0, 8) },
            new Meter((p.Settled, "SuccessInk"), (p.PendingAmount - p.OverdueAmount, "GoldDeep"), (p.OverdueAmount, "ErrorInk")));
        var overdue = p.Overdue > 0
            ? Note(Glyph.Warning, $"{Count(p.Overdue, "overdue invoice")}, {Money.Rupees(p.OverdueAmount)}", "ErrorInk")
            : Note(Glyph.Done, now.Issued == 0 ? "Nothing to collect" : "None overdue", "SuccessInk");

        return new Tiles(12, w => w >= 1060 ? 4 : 2,
            (1, Card("billed", "Royal", Glyph.Calculator, "Revenue billed", now.Billed, x => Money.Rupees(Math.Round(x, 2)),
                $"Taxable {Money.Rupees(now.Taxable)} + GST {Money.Rupees(now.Gst)}", new Spark(trend.Select(x => x.Billed), false, "Royal"), Change(now.Billed, p.Before?.Billed),
                () => Invoices(from: span.From, to: span.To))),
            (1, Card("issued", "Navy", Glyph.Invoice, "Invoices issued", now.Issued, x => Math.Round(x).ToString("N0", CultureInfo.InvariantCulture),
                now.Issued == 0 ? "None issued in this period" : $"Average {Money.Rupees(Math.Round(now.Billed / now.Issued, 2))} each", new Spark(trend.Select(x => (decimal)x.Issued), true, "Navy"),
                Change(now.Issued, p.Before?.Issued), () => Invoices(from: span.From, to: span.To))),
            (1, Card("paid", "SuccessInk", Glyph.Completed, "Paid invoices", p.Paid, x => Math.Round(x).ToString("N0", CultureInfo.InvariantCulture),
                $"{Money.Rupees(now.Received)} received in this period", paid,
                Note(null, now.Issued == 0 ? "No invoices in this period" : $"{p.Paid:N0} of {now.Issued:N0} fully paid", "InkSoft"), () => Invoices(InvoiceView.Paid, span.From, span.To))),
            (1, Card("pending", "GoldDeep", Glyph.Clock, "Pending invoices", p.Pending, x => Math.Round(x).ToString("N0", CultureInfo.InvariantCulture),
                $"{Money.Rupees(p.PendingAmount)} still due", pending, overdue, () => Invoices(InvoiceView.Due, span.From, span.To))));
    }

    private Button Card(string key, string accent, string glyph, string title, decimal value, Func<decimal, string> format, string support, FrameworkElement visual, FrameworkElement foot, Action open)
    {
        var tile = new Notch { Width = 34, Height = 34, Cut = 8, Background = Ui.Brush(accent) };
        var icon = Ui.Icon(glyph, 16);
        (icon.Foreground, icon.HorizontalAlignment) = (Brushes.White, HorizontalAlignment.Center);
        tile.Child = icon;
        var arrow = Ui.Icon(Glyph.Next, 11, "InkSoft");
        (arrow.Opacity, arrow.VerticalAlignment) = (0.45, VerticalAlignment.Center);
        var move = new TranslateTransform();
        arrow.RenderTransform = move;
        var head = new DockPanel();
        DockPanel.SetDock(tile, Dock.Left);
        DockPanel.SetDock(arrow, Dock.Right);
        head.Children.Add(tile);
        head.Children.Add(arrow);
        head.Children.Add(new TextBlock { Text = title, Style = Ui.Style("Strong"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 6, 0), TextTrimming = TextTrimming.CharacterEllipsis });

        var figure = new Ticker(format) { Style = Ui.Style("Figure"), FontSize = 27, Margin = new Thickness(0, 14, 0, 0) };
        figure.Set(shown.GetValueOrDefault(key), value);
        shown[key] = value;
        var supporting = new TextBlock { Text = support, Style = Ui.Style("Small"), FontSize = 12.5, Margin = new Thickness(0, 1, 0, 0) };
        var holder = new Border { Height = 46, Margin = new Thickness(0, 10, 0, 0), Child = visual, VerticalAlignment = VerticalAlignment.Top };
        visual.VerticalAlignment = VerticalAlignment.Bottom;
        foot.Margin = new Thickness(0, 10, 0, 0);
        var sheet = new Border
        {
            Background = Brushes.White, BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(1), Padding = new Thickness(16, 15, 16, 14),
            Child = Ui.Stack(head, figure, supporting, holder, foot),
        };
        var rule = new Border { Height = 3, Background = Ui.Brush(accent), VerticalAlignment = VerticalAlignment.Top };
        var lift = new TranslateTransform();
        var button = new Button { Template = Plain, Cursor = System.Windows.Input.Cursors.Hand, FocusVisualStyle = Ui.Style("FocusRing"), RenderTransform = lift, Content = new Grid { Children = { sheet, rule } } };
        AutomationProperties.SetName(button, $"{title}, {format(value)}. {support}. Opens the invoices.");
        button.MouseEnter += (_, _) =>
        {
            sheet.BorderBrush = Ui.Brush("Line");
            Motion.Animate(lift, TranslateTransform.YProperty, lift.Y, -2, 120);
            Motion.Animate(move, TranslateTransform.XProperty, move.X, 3, 120);
            arrow.Opacity = 1;
        };
        button.MouseLeave += (_, _) =>
        {
            sheet.BorderBrush = Ui.Brush("LineMid");
            Motion.Animate(lift, TranslateTransform.YProperty, lift.Y, 0, 120);
            Motion.Animate(move, TranslateTransform.XProperty, move.X, 0, 120);
            arrow.Opacity = 0.45;
        };
        button.Click += (_, _) => open();
        return button;
    }

    private static StackPanel Note(string? glyph, string text, string brush)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph is not null) { var icon = Ui.Icon(glyph, 12, brush); icon.Margin = new Thickness(0, 1, 6, 0); row.Children.Add(icon); }
        row.Children.Add(new TextBlock { Text = text, Foreground = Ui.Brush(brush), FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        return row;
    }

    /// <summary>The change against the earlier period, only when the records allow a fair comparison.</summary>
    private StackPanel Change(decimal now, decimal? before)
    {
        if (before is not { } earlier) return Note(null, "No earlier records to compare", "InkSoft");
        var when = $"than {Range(span.PreviousFrom, span.PreviousTo)}";
        if (earlier == 0) return now == 0 ? Note(null, "None in either period", "InkSoft") : Note(Glyph.Up, $"Up from none, {Range(span.PreviousFrom, span.PreviousTo)}", "SuccessInk");
        var change = (now - earlier) / earlier;
        if (Math.Abs(change) < 0.0005m) return Note(null, $"Same as {Range(span.PreviousFrom, span.PreviousTo)}", "InkSoft");
        return change > 0 ? Note(Glyph.Up, $"{change:0.#%} more {when}", "SuccessInk") : Note(Glyph.Down, $"{-change:0.#%} less {when}", "ErrorInk");
    }

    // ---- Chart and recent invoices ----

    private static bool countsView;

    private Border ChartPanel(PeriodFigures p)
    {
        var trend = p.Trend();
        var chart = new TrendChart { Height = 290 };
        chart.Opened += x => Invoices(from: x.From, to: x.To);
        var grain = trend.Count == p.Days.Count ? "By day" : trend.Count > 0 && trend[0].To.DayNumber - trend[0].From.DayNumber >= 6 && trend.Count < 20 && p.Days.Count <= 120 ? "By week" : "By month";
        var heading = new TextBlock { Style = Ui.Style("Heading") };
        var legend = new WrapPanel { Margin = new Thickness(0, 6, 0, 12) };
        void Show()
        {
            heading.Text = countsView ? "Invoices issued" : "Billed and received";
            legend.Children.Clear();
            if (countsView) legend.Children.Add(Key("Royal", "Issued", p.Now.Issued.ToString("N0", CultureInfo.InvariantCulture)));
            else { legend.Children.Add(Key("Royal", "Billed", Money.Rupees(p.Now.Billed))); legend.Children.Add(Key("GoldDeep", "Received", Money.Rupees(p.Now.Received))); }
            legend.Children.Add(new TextBlock { Text = $"{grain}, {Range(p.Span.ChartFrom, p.Span.To)}", Style = Ui.Style("Small"), VerticalAlignment = VerticalAlignment.Center });
            chart.Show(trend, countsView);
        }
        var view = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        foreach (var (counts, name) in new[] { (false, "Amounts"), (true, "Invoices") })
        {
            var option = new RadioButton { Content = name, Style = Ui.Style("Segment"), GroupName = "ChartView", IsChecked = counts == countsView, Height = 28, FontSize = 12.5 };
            AutomationProperties.SetName(option, "Chart: " + name);
            option.Checked += (_, _) => { countsView = counts; Show(); };
            view.Children.Add(option);
        }
        var top = new DockPanel();
        DockPanel.SetDock(view, Dock.Right);
        top.Children.Add(view);
        top.Children.Add(heading);
        Show();

        var area = new Grid { Children = { chart } };
        if (p.Now.Billed + p.Now.Received == 0)
        {
            var empty = Ui.Stack(new TextBlock { Text = $"No invoices or payments, {PeriodName}", Style = Ui.Style("Strong"), HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Choose another period above, or make an invoice.", Style = Ui.Style("Small"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 10) });
            if (home.Session.Role.Allows(Permission.EditInvoices)) { var make = Ui.Button("New invoice", "Secondary", home.NewInvoice); make.HorizontalAlignment = HorizontalAlignment.Center; empty.Children.Add(make); }
            var card = new Border { Background = Brushes.White, BorderBrush = Ui.Brush("LineSoft"), BorderThickness = new Thickness(1), Padding = new Thickness(22, 16, 22, 16), Child = empty, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            area.Children.Add(card);
        }
        var panel = Ui.Stack(top, legend, area);
        panel.Margin = new Thickness(18, 14, 18, 14);
        return Ui.Sheet(panel);
    }

    private static StackPanel Key(string brush, string name, string value) => new()
    {
        Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new Border { Width = 10, Height = 10, Background = Ui.Brush(brush), Margin = new Thickness(0, 0, 7, 0) },
            new TextBlock { Text = name, Style = Ui.Style("Small"), FontSize = 12.5, Margin = new Thickness(0, 0, 6, 0) },
            new TextBlock { Text = value, Style = Ui.Style("Strong"), FontSize = 13 },
        },
    };

    private Border Recent(IReadOnlyList<InvoiceRow> latest)
    {
        var list = new StackPanel();
        foreach (var x in latest)
        {
            var status = InvoicesPage.Show(x.Status, x.PaymentState);
            var initials = new Notch { Width = 34, Height = 34, Cut = 7, Background = Ui.Brush(x.Status == InvoiceStatus.Issued ? "Wash" : "Ground"),
                Child = new TextBlock { Text = Ui.Initials(x.CustomerName), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("RoyalDark"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            var left = Ui.Stack(new TextBlock { Text = x.CustomerName, Style = Ui.Style("Strong"), TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = $"{x.Number ?? "Draft"}  ·  {Ui.Date(x.Date)}", Style = Ui.Style("Small") });
            left.Margin = new Thickness(10, 0, 8, 0);
            left.VerticalAlignment = VerticalAlignment.Center;
            var tag = Ui.Tag(status);
            tag.HorizontalAlignment = HorizontalAlignment.Right;
            tag.Margin = new Thickness(0, 3, 0, 0);
            var right = Ui.Stack(new TextBlock { Text = Money.Show(x.Total), Style = Ui.Style("Strong"), TextAlignment = TextAlignment.Right, Foreground = Ui.Brush(x.Status == InvoiceStatus.Cancelled ? "InkSoft" : "Ink") }, tag);
            var row = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };
            DockPanel.SetDock(initials, Dock.Left);
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(initials);
            row.Children.Add(right);
            row.Children.Add(left);
            var open = new Button { Style = Ui.Style("RowButton"), Padding = new Thickness(18, 0, 18, 0), Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(open, $"{x.Number ?? "Draft"}, {x.CustomerName}, {Money.Rupees(x.Total)}, {status}");
            open.Click += (_, _) => home.Open("Invoices", new InvoicePage(home, x.Id));
            if (list.Children.Count > 0) list.Children.Add(new Border { Height = 1, Background = Ui.Brush("LineSoft"), Margin = new Thickness(18, 0, 18, 0) });
            list.Children.Add(open);
        }
        var all = Ui.Button("View all", "Link", () => Invoices());
        var top = new DockPanel { Margin = new Thickness(18, 14, 18, 8) };
        DockPanel.SetDock(all, Dock.Right);
        top.Children.Add(all);
        top.Children.Add(new TextBlock { Text = "Recent invoices", Style = Ui.Style("Heading") });
        var panel = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);
        panel.Children.Add(list);
        return Ui.Sheet(panel);
    }

    // ---- Below ----

    private static StackPanel Swatch(string brush, string name) => new()
    {
        Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        Children = { new Border { Width = 10, Height = 10, Background = Ui.Brush(brush), Margin = new Thickness(0, 0, 6, 0) }, new TextBlock { Text = name, Style = Ui.Style("Small") } },
    };

    /// <summary>The bar and, below it, one row for each age. Also used on the customer page.</summary>
    internal static StackPanel Due(Ageing due, Action<int>? open)
    {
        var panel = Ui.Stack(new TextBlock { Text = Money.Rupees(due.Total), Style = Ui.Style("Figure"), FontSize = 26, Margin = new Thickness(0, 0, 0, 10) }, new AgeBar(due) { Margin = new Thickness(0, 0, 0, 8) });
        for (var i = 0; i < 4; i++)
        {
            var index = i;
            var row = Ui.Columns(8, (1.5, Swatch("Age" + i, Ageing.Names[i])), (0.9, new TextBlock { Text = due.Counts[i] == 0 ? "" : Count(due.Counts[i], "invoice"), Style = Ui.Style("Small"), VerticalAlignment = VerticalAlignment.Center }),
                (1.1, new TextBlock { Text = Money.Show(due.Amounts[i]), Style = Ui.Style("Strong"), TextAlignment = TextAlignment.Right, Foreground = Ui.Brush(due.Amounts[i] == 0 ? "InkSoft" : "Ink") }));
            ((FrameworkElement)row.Children[0]).Margin = new Thickness(0);
            if (open is null) { row.Margin = new Thickness(0, 4, 0, 4); panel.Children.Add(row); continue; }
            var button = new Button { Style = Ui.Style("RowButton"), Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(-6, 0, -6, 0), Content = row, IsEnabled = due.Counts[i] > 0 };
            AutomationProperties.SetName(button, $"{Ageing.Names[i]}, {Money.Rupees(due.Amounts[i])}");
            button.Click += (_, _) => open(index);
            panel.Children.Add(button);
        }
        return panel;
    }

    private UIElement Collect(IReadOnlyList<DueInvoice> due)
    {
        if (due.Count == 0) return Ui.Text("Every invoice is fully paid.");
        var panel = new StackPanel();
        foreach (var x in due)
        {
            var age = x.Days <= 0 ? "Billed today" : $"{Count(x.Days, "day")} old";
            var main = Ui.Columns(8, (1.6, Ui.Stack(new TextBlock { Text = x.Customer, Style = Ui.Style("Strong"), TextTrimming = TextTrimming.CharacterEllipsis }, new TextBlock { Text = $"{x.Number}  {x.Phone}", Style = Ui.Style("Small") })),
                (1, Ui.Stack(new TextBlock { Text = Money.Show(x.Balance), Style = Ui.Style("Strong"), TextAlignment = TextAlignment.Right }, new TextBlock { Text = x.Overdue ? "Overdue, " + age : age, Style = Ui.Style("Small"), TextAlignment = TextAlignment.Right, Foreground = Ui.Brush(x.Overdue ? "ErrorInk" : "InkSoft") })));
            var open = new Button { Style = Ui.Style("RowButton"), Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(-6, 0, 2, 0), Content = main };
            AutomationProperties.SetName(open, $"{x.Customer}, {x.Number}, {Money.Rupees(x.Balance)}, {age}");
            open.Click += (_, _) => home.Open("Invoices", new InvoicePage(home, x.Id));
            var row = new DockPanel();
            if (home.Session.Role.Allows(Permission.RecordPayments))
            {
                var pay = Ui.Tool(Glyph.Payment, $"Record payment for {x.Number}", () =>
                {
                    if (!RecordForms.Payment(home.Session, x.Id)) return;
                    Load();
                    home.RefreshAlerts();
                    home.Notify($"Payment saved for {x.Number}");
                });
                DockPanel.SetDock(pay, Dock.Right);
                row.Children.Add(pay);
            }
            row.Children.Add(open);
            panel.Children.Add(row);
        }
        return panel;
    }

    private static UIElement Shares(IReadOnlyList<Share> shares, string brush, Action<long>? open)
    {
        if (shares.Count == 0) return Ui.Text("Nothing billed in this period.");
        var (panel, most) = (new StackPanel(), shares.Max(x => x.Amount));
        foreach (var x in shares)
        {
            var bar = new Grid { Height = 5, Margin = new Thickness(0, 4, 0, 0), Background = Ui.Brush("Ground") };
            var share = most == 0 ? 0 : (double)(x.Amount / most);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
            var grow = new ScaleTransform();
            bar.Children.Add(new Border { Background = Ui.Brush(brush), RenderTransform = grow });
            bar.Loaded += (_, _) => Motion.Animate(grow, ScaleTransform.ScaleXProperty, 0, 1, 320);
            var row = Ui.Stack(Ui.Columns(8, (1.5, new TextBlock { Text = x.Name, Style = Ui.Style("Strong"), FontWeight = FontWeights.Normal, ToolTip = Count(x.Count, "invoice"), TextTrimming = TextTrimming.CharacterEllipsis }), (1, new TextBlock { Text = Money.Show(x.Amount), Style = Ui.Style("Strong"), TextAlignment = TextAlignment.Right })), bar);
            if (open is null || x.Id is not { } id) { row.Margin = new Thickness(0, 6, 0, 8); panel.Children.Add(row); continue; }
            var button = new Button { Style = Ui.Style("RowButton"), Padding = new Thickness(6, 6, 6, 8), Margin = new Thickness(-6, 0, -6, 0), Content = row };
            AutomationProperties.SetName(button, $"{x.Name}, {Money.Rupees(x.Amount)}");
            button.Click += (_, _) => open(id);
            panel.Children.Add(button);
        }
        return panel;
    }

    /// <summary>What to do in a new installation, in order, ticked off from the real records.</summary>
    private Border FirstSteps()
    {
        var company = new CompanyStore(App.Db).Get();
        var services = new Catalogue(App.Db).Search(home.Session).Count;
        (bool Done, string Title, string Text, string Action, Action Open)[] steps =
        [
            (company.BankAccount.Length > 0, "Complete your company details", "Your name, address and GSTIN are in. Add the bank account and terms that customers should see on the invoice.", "Open settings", () => home.Open("Settings", new SettingsPage(home, (MainWindow)Window.GetWindow(home)!))),
            (services > 0, "Add your items and prices", "CNC laser cutting, bending, laser welding, powder coating: each with its price, GST and HSN or SAC code, so that a bill fills itself in.", "Add an item", () => { if (RecordForms.Item(home.Session, null) is not null) Load(); }),
            (false, "Make the first invoice", "The customer can be added on the way. Enter sheet sizes to work out weight or area.", "New invoice", home.NewInvoice),
        ];
        var next = Array.FindIndex(steps, x => !x.Done);
        var panel = new StackPanel();
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            var mark = new Notch { Width = 34, Height = 34, Cut = 8, VerticalAlignment = VerticalAlignment.Top, Background = Ui.Brush(step.Done ? "SuccessFill" : i == next ? "Navy" : "Ground") };
            mark.Child = step.Done ? Ui.Icon(Glyph.Done, 15, "SuccessInk") : new TextBlock { Text = (i + 1).ToString(), Style = Ui.Style("Heading"), Foreground = i == next ? Brushes.White : Ui.Brush("InkSoft") };
            ((FrameworkElement)mark.Child).HorizontalAlignment = HorizontalAlignment.Center;
            ((FrameworkElement)mark.Child).VerticalAlignment = VerticalAlignment.Center;
            var button = Ui.Button(step.Action, i == next ? "Primary" : "Secondary", step.Open);
            button.MinWidth = 130;
            var row = new DockPanel { Margin = new Thickness(0, 14, 0, 14) };
            DockPanel.SetDock(mark, Dock.Left);
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(mark);
            row.Children.Add(button);
            var words = Ui.Stack(new TextBlock { Text = step.Title, Style = Ui.Style("Strong"), FontSize = 14.5 }, Ui.Text(step.Text));
            words.Margin = new Thickness(16, 0, 30, 0);
            row.Children.Add(words);
            if (i > 0) panel.Children.Add(new Border { Height = 1, Background = Ui.Brush("LineSoft") });
            panel.Children.Add(row);
        }
        return Ui.Sheet(Ui.Zone("No invoices yet. Three steps to the first one", null, panel));
    }
}

/// <summary>Zones of a sheet side by side with a line between them, or one below the other when there is no room.</summary>
public sealed class Zones : Grid
{
    private readonly (double Weight, FrameworkElement Zone)[] zones;
    private readonly double room;
    private bool? stacked;

    public Zones(double room, params (double Weight, FrameworkElement Zone)[] zones)
    {
        (this.room, this.zones) = (room, zones);
        Arrange(false);
        SizeChanged += (_, e) => Arrange(e.NewSize.Width < this.room);
    }

    private void Arrange(bool stack)
    {
        if (stack == stacked) return;
        stacked = stack;
        Children.Clear();
        ColumnDefinitions.Clear();
        RowDefinitions.Clear();
        for (var i = 0; i < zones.Length; i++)
        {
            if (i > 0)
            {
                var line = new Border { Background = Ui.Brush("LineMid") };
                if (stack) { line.Height = 1; RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); SetRow(line, RowDefinitions.Count - 1); }
                else { line.Width = 1; ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); SetColumn(line, ColumnDefinitions.Count - 1); }
                Children.Add(line);
            }
            var zone = zones[i].Zone;
            if (stack) { RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); SetRow(zone, RowDefinitions.Count - 1); SetColumn(zone, 0); }
            else { ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(zones[i].Weight, GridUnitType.Star) }); SetColumn(zone, ColumnDefinitions.Count - 1); SetRow(zone, 0); }
            Children.Add(zone);
        }
    }
}
