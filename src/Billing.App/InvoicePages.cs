using System.Diagnostics;
using System.IO;
using System.Printing;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Billing.Core;
using Billing.Data;
using Billing.Documents;
using Microsoft.Win32;

namespace Billing.App;

/// <summary>The printed invoice on the screen.</summary>
public static class InvoicePaper
{
    public static StackPanel Sheets(Invoice invoice)
    {
        var document = new InvoiceDocument(invoice);
        var sheets = new StackPanel { Margin = new Thickness(16, 16, 16, 0) };
        for (var i = 0; i < document.PageCount; i++)
        {
            var picture = new Image { Source = new DrawingImage(document.Visual(i).Drawing), Stretch = Stretch.Uniform };
            AutomationProperties.SetName(picture, $"Invoice page {i + 1}");
            sheets.Children.Add(new Border { Background = Brushes.White, BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(1), MaxWidth = InvoiceDocument.Size.Width, Margin = new Thickness(0, 0, 0, 16), Child = picture });
        }
        return sheets;
    }

    public static ScrollViewer Viewer(Invoice invoice) => new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Ui.Brush("Ground"), Content = Sheets(invoice), Focusable = true, FocusVisualStyle = Ui.Style("FocusRing") };

    /// <summary>The invoice in a window of its own, before it is saved.</summary>
    public static void Show(Invoice invoice)
    {
        var viewer = Viewer(invoice);
        viewer.FocusVisualStyle = null; // it fills the window, so there is nothing else to tell it apart from
        var window = Dialog.Frame("Preview, not saved yet", viewer, 820);
        (window.SizeToContent, window.Height) = (SizeToContent.Manual, Math.Min(SystemParameters.WorkArea.Height - 30, 1100));
        window.Loaded += (_, _) => viewer.Focus();
        window.ShowDialog();
    }
}

/// <summary>What can be done with a saved invoice, from the list or from its own page.</summary>
public static class InvoiceActions
{
    public static bool Try(HomeView home, Action work)
    {
        try { work(); return true; }
        catch (BillingException problem) { home.Notify(problem.Message, error: true); }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or PrintQueueException or PrintSystemException)
        {
            App.Log(problem);
            home.Notify(problem.Message, error: true);
        }
        return false;
    }

    public static void SavePdf(HomeView home, Invoice invoice) => Try(home, () =>
    {
        var file = InvoiceFiles.PdfFor(App.Db.Paths, invoice.Number!, invoice.Input.Date);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // Written beside the old file first, so a failure never leaves a damaged PDF.
        using (var target = File.Create(file + ".part")) new InvoiceDocument(invoice).SavePdf(target);
        File.Move(file + ".part", file, overwrite: true);
        home.Notify($"Saved as {file}", action: ("Open the PDF", () => Try(home, () => Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose())));
    });

    /// <summary>
    /// Deletes a draft, or the newest invoice of its series, after a confirmation that names it. The invoice's own PDF goes with it.
    /// Any other invoice is cancelled instead, so the invoice numbers keep running without a gap.
    /// </summary>
    /// <returns>True when the invoice was deleted.</returns>
    public static bool Delete(HomeView home, long id)
    {
        var store = new Invoices(App.Db);
        Invoice invoice;
        try
        {
            invoice = store.Get(home.Session, id);
            if (store.WhyNotDelete(home.Session, id) is { } why) { home.Notify(why, error: true); return false; }
        }
        catch (BillingException problem) { home.Notify(problem.Message, error: true); return false; }
        var question = invoice.Number is { } number
            ? $"Are you sure you want to delete invoice {number}? This action will remove the invoice and its associated locally generated PDF."
              + (invoice.Paid > 0 ? $" The {Money.Rupees(invoice.Paid)} received on it is removed with it." : "")
              + $"\n\nThe next invoice will take the number {number} again. This cannot be undone."
            : $"Are you sure you want to delete this draft for {invoice.Customer.Name}, {Money.Rupees(invoice.Totals.GrandTotal)}? It has no number and no PDF. This cannot be undone.";
        if (!Dialog.Confirm(question, invoice.Number is null ? "Delete draft?" : "Delete invoice?", "Confirm delete", "Cancel")) return false;
        try { store.Delete(home.Session, id); }
        catch (BillingException problem) { home.Notify(problem.Message, error: true); return false; }
        if (invoice.Number is null) { home.Notify("Draft deleted"); return true; }
        RemovePdf(home, invoice, $"{invoice.Number} deleted");
        return true;
    }

    /// <summary>Removes the invoice's own PDF and says what happened. A failure is reported, never passed off as done.</summary>
    private static void RemovePdf(HomeView home, Invoice invoice, string done)
    {
        try
        {
            var removed = InvoiceFiles.RemovePdf(App.Db.Paths, invoice.Number!, invoice.Input.Date);
            home.Notify(removed is null ? $"{done}. There was no saved PDF to remove." : $"{done}, and its PDF removed");
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or BillingException)
        {
            App.Log(problem);
            home.Notify($"{done}, but its PDF could not be removed: {problem.Message}", error: true);
        }
    }

    /// <returns>True when the invoice was cancelled.</returns>
    public static bool Cancel(HomeView home, Invoice invoice)
    {
        if (!Reason("Cancel invoice", "Cancel this invoice", $"{invoice.Number} keeps its number and stays in your records, marked as cancelled. Its saved PDF is removed. This cannot be reversed.",
                reason => new Invoices(App.Db).Cancel(home.Session, invoice.Id, reason)))
            return false;
        RemovePdf(home, invoice, $"{invoice.Number} cancelled");
        return true;
    }

    internal static bool Reason(string title, string action, string explanation, Action<string> work)
    {
        var reason = new TextField { Label = "Reason", MaxLength = 200 };
        var words = Ui.Text(explanation, below: 14);
        words.TextWrapping = TextWrapping.Wrap;
        return Dialog.Show(title, action, [words, reason], () => { var text = reason.Text; return () => work(text); }, 440);
    }

    public static void Print(HomeView home, Invoice invoice) => Try(home, () =>
    {
        // The second copy of goods goes with the transporter. For job work there is no transporter's copy.
        string[] labels = invoice.Input.WorkType == WorkType.Supply ? ["Original for recipient", "Duplicate for transporter", "Triplicate for supplier"] : ["Original for recipient", "Duplicate for supplier"];
        var copies = new ChoiceField("Copies", [.. labels.Select((_, i) => ((object?)(i + 1), i == 0 ? "Original only" : string.Join(", ", labels.Take(i + 1).Select(x => x.Split(' ')[0]))))]);
        var count = 0;
        if (!Dialog.Show($"Print {invoice.Number}", "Choose printer", [copies], () => { count = (int)copies.Value!; return () => { }; }, 400)) return;
        var dialog = new PrintDialog();
        dialog.PrintTicket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);
        if (dialog.ShowDialog() != true) return;
        dialog.PrintDocument(InvoiceDocument.Print([.. labels.Take(count).Select(x => new InvoiceDocument(invoice, x))]), $"Invoice {invoice.Number}");
        home.Notify($"{invoice.Number} sent to the printer");
    });
}

/// <summary>Saved invoices: every invoice, with filters above, totals below, actions on each row, and the chosen one shown as paper beside the list.</summary>
public sealed class InvoicesPage : UserControl, IWide
{
    private const int PageSize = 50;
    private static readonly (InvoiceView View, string Name)[] Views = [(InvoiceView.All, "All"), (InvoiceView.Due, "Not fully paid"), (InvoiceView.Overdue, "Overdue"), (InvoiceView.Paid, "Paid"), (InvoiceView.Draft, "Drafts"), (InvoiceView.Cancelled, "Cancelled")];

    private readonly HomeView home;
    private readonly Invoices store = new(App.Db);
    private readonly Table<InvoiceRow> table;
    private readonly ContentControl paper = new() { Focusable = false };
    private readonly DispatcherTimer wait = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private Action reload = () => { };

    public static string Show(InvoiceStatus status, PaymentState payment) => status != InvoiceStatus.Issued ? status.ToString() : payment switch { PaymentState.PartPaid => "Part paid", _ => payment.ToString() };

    /// <param name="actions">Buttons for each row, on the Saved invoices page.</param>
    public static Table<InvoiceRow> Table(HomeView home, bool sortable, Func<InvoiceRow, FrameworkElement>? actions = null)
    {
        string? Sort(InvoiceSort sort) => sortable ? sort.ToString() : null;
        List<Col<InvoiceRow>> columns =
        [
            new("Number", 108, x => x.Number ?? "Draft", Sort: Sort(InvoiceSort.Number), Strong: true), new("Date", 100, x => Ui.Date(x.Date), Sort: Sort(InvoiceSort.Date)),
            new("Customer", 0, x => x.CustomerName, Sort: Sort(InvoiceSort.Customer)), new("Total", 116, x => Money.Show(x.Total), Right: true, Sort: Sort(InvoiceSort.Total), Strong: true),
            new("Balance", 112, x => x.Balance == 0 ? "" : Money.Show(x.Balance), Right: true, Sort: Sort(InvoiceSort.Balance)), new("Status", 110, x => Show(x.Status, x.PaymentState), Build: x => Ui.Tag(Show(x.Status, x.PaymentState))),
        ];
        if (actions is not null) columns.Add(new("Actions", 158, _ => "", Build: actions));
        var table = new Table<InvoiceRow>("Invoices", x => home.Open("Invoices", new InvoicePage(home, x.Id)), [.. columns]);
        if (sortable) table.SetSort(nameof(InvoiceSort.Date), true); else table.Flow();
        return table;
    }

    /// <param name="age">One of the four ages of <see cref="Ageing"/>, from the home page.</param>
    public InvoicesPage(HomeView home, Customer? customer = null, string text = "", InvoiceView view = InvoiceView.All, DateOnly? from = null, DateOnly? to = null, int? age = null)
    {
        this.home = home;
        var session = home.Session;
        var periods = Periods(App.Db.Today).ToList();
        if (from is { } first && to is { } last && !periods.Any(x => x.From == first && x.To == last)) periods.Insert(0, (first.ToString("MMMM yyyy"), first, last));
        var search = new TextField { Label = "Search number, customer or PO", Text = text };
        var period = new ChoiceField("Dates", [(null, "Any date"), .. periods.Select(x => ((object?)(x.From, x.To), x.Name))]) { Value = from is null || to is null ? null : (from.Value, to.Value) };
        var (least, most) = (new TextField { Label = "Total from (₹)", MaxLength = 12 }, new TextField { Label = "Total to (₹)", MaxLength = 12 });
        var clear = Ui.IconButton(Glyph.Close, "Clear filters", "Quiet", () => home.Open("Invoices", new InvoicesPage(home)));
        clear.Margin = new Thickness(0, 5, 0, 0);
        var filters = Ui.TitleBlock([(1.7, Ui.Find(search)), (1.35, Ui.Bare(period)), (0.9, Ui.Bare(least)), (0.9, Ui.Bare(most)), (0.85, clear)]);

        var deletable = (IReadOnlySet<string>)new HashSet<string>();
        bool May(Permission permission) => session.Role.Allows(permission);
        // Words, not bare icons: these are the main things done with a saved invoice.
        FrameworkElement Actions(InvoiceRow x)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            void Add(string text, string name, string? brush, Action click)
            {
                var button = Ui.Button(text, "Link", click);
                (button.Margin, button.FontSize, button.Cursor) = (new Thickness(0, 0, 12, 0), 13, Cursors.Hand);
                if (brush is not null) button.Foreground = Ui.Brush(brush);
                AutomationProperties.SetName(button, $"{name} {x.Number ?? "draft of " + x.CustomerName}");
                row.Children.Add(button);
            }
            Add("View", "View", null, () => home.Open("Invoices", new InvoicePage(home, x.Id)));
            if (x.Status != InvoiceStatus.Cancelled && May(Permission.EditInvoices)) Add("Edit", "Edit", null, () => InvoiceActions.Try(home, () => home.Open("Invoices", new InvoiceEditor(home, store.Get(session, x.Id)))));
            if (x.Status == InvoiceStatus.Draft ? May(Permission.EditInvoices) : x.Number is { } number && deletable.Contains(number) && May(Permission.CancelInvoices))
                Add("Delete", "Delete", "ErrorInk", () => { if (InvoiceActions.Delete(home, x.Id)) reload(); });
            else if (x.Status == InvoiceStatus.Issued && May(Permission.CancelInvoices))
                Add("Cancel", "Cancel", "ErrorInk", () => InvoiceActions.Try(home, () => { if (InvoiceActions.Cancel(home, store.Get(session, x.Id))) reload(); }));
            return row;
        }
        table = Table(home, sortable: true, Actions);
        var counts = new Dictionary<InvoiceView, TextBlock>();
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var (page, count) = (0, 0L);
        var (shown, money) = (new TextBlock { Style = Ui.Style("Small"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Style = Ui.Style("Strong"), VerticalAlignment = VerticalAlignment.Center });
        Button previous = null!, next = null!;
        void Load(bool restart = true)
        {
            if (restart) page = 0;
            InvoiceFilter filter;
            try
            {
                var dates = ((DateOnly From, DateOnly To)?)period.Value;
                filter = new InvoiceFilter(search.Text, dates?.From, dates?.To, CustomerId: customer?.Id, Minimum: Ui.NumberOrNull(least.Text, ""), Maximum: Ui.NumberOrNull(most.Text, ""), OldestFirst: !table.Descending, Limit: PageSize, Offset: page * PageSize,
                    View: view, Sort: Enum.Parse<InvoiceSort>(table.SortedBy!), MinimumAge: age switch { 1 => 31, 2 => 61, 3 => 91, _ => null }, MaximumAge: age switch { 0 => 30, 1 => 60, 2 => 90, _ => null });
            }
            catch (BillingException) { return; } // an amount that is still being typed; the box is marked
            var (rows, sums, all) = (store.Search(session, filter), store.Summarise(session, filter), store.Counts(session, filter));
            deletable = store.Deletable(session);
            var kept = table.Selected?.Id;
            table.Show(rows, x => x.Id == (rows.Any(y => y.Id == kept) ? kept : rows.FirstOrDefault()?.Id));
            foreach (var (key, label) in counts) label.Text = all[key] == 0 ? "" : $"  {all[key]}";
            count = sums.Count;
            shown.Text = count == 0 ? "No invoices match" : count <= PageSize ? DashboardPage.Count(count, "invoice") : $"{page * PageSize + 1} to {page * PageSize + rows.Count} of {count}";
            money.Text = count == 0 ? "" : $"Total {Money.Rupees(sums.Total)}" + (sums.Balance > 0 ? $"     Balance {Money.Rupees(sums.Balance)}" : "");
            (previous.IsEnabled, next.IsEnabled) = (page > 0, (page + 1) * PageSize < count);
            previous.Visibility = next.Visibility = count > PageSize ? Visibility.Visible : Visibility.Collapsed;
            if (rows.Count == 0) Paper(null);
        }
        previous = Ui.Tool(Glyph.Previous, "Previous page", () => { page--; Load(false); });
        next = Ui.Tool(Glyph.Next, "Next page", () => { page++; Load(false); });
        foreach (var (key, name) in Views)
        {
            var number = counts[key] = new TextBlock { Foreground = Ui.Brush("InkSoft"), FontWeight = FontWeights.Normal };
            var tab = new RadioButton { Style = Ui.Style("SubTab"), GroupName = "InvoiceViews", Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = name }, number } }, IsChecked = key == view };
            AutomationProperties.SetName(tab, $"Show {name.ToLowerInvariant()}");
            tab.Checked += (_, _) => { view = key; Load(); };
            tabs.Children.Add(tab);
        }
        foreach (var box in new[] { least.Box, most.Box }) box.TextChanged += (_, _) => { LineEditor.Mark(box); Load(); };
        search.Box.TextChanged += (_, _) => Load();
        period.Changed += () => Load();
        table.Sorted += () => Load();
        table.Chosen += _ => { wait.Stop(); wait.Start(); };
        wait.Tick += (_, _) => { wait.Stop(); if (paper.IsVisible) Paper(table.Selected); };
        reload = () => Load(false);

        var foot = new DockPanel { Margin = new Thickness(12, 0, 8, 0), Height = 38 };
        var turn = new StackPanel { Orientation = Orientation.Horizontal, Children = { previous, next } };
        DockPanel.SetDock(turn, Dock.Right);
        DockPanel.SetDock(shown, Dock.Left);
        foot.Children.Add(turn);
        foot.Children.Add(shown);
        foot.Children.Add(money);
        money.Margin = new Thickness(0, 0, 14, 0);
        money.HorizontalAlignment = HorizontalAlignment.Right;
        var line = new Border { Child = foot, BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(0, 1, 0, 0) };
        var list = new DockPanel();
        filters.BorderThickness = new Thickness(0);
        DockPanel.SetDock(filters, Dock.Top);
        DockPanel.SetDock(line, Dock.Bottom);
        list.Children.Add(filters);
        list.Children.Add(line);
        list.Children.Add(table);
        var beside = Ui.Sheet(paper);
        (beside.Width, beside.Margin) = (420, new Thickness(14, 0, 0, 0));
        var body = new DockPanel();
        DockPanel.SetDock(tabs, Dock.Top);
        DockPanel.SetDock(beside, Dock.Right);
        body.Children.Add(tabs);
        body.Children.Add(beside);
        body.Children.Add(Ui.Sheet(list));
        SizeChanged += (_, e) =>
        {
            var visible = e.NewSize.Width >= 1120 ? Visibility.Visible : Visibility.Collapsed;
            if (beside.Visibility != visible) beside.Visibility = visible;
            beside.Width = Math.Clamp(e.NewSize.Width * 0.33, 370, 520);
        };
        beside.IsVisibleChanged += (_, _) => { if (beside.IsVisible) Paper(table.Selected); };
        Content = Ui.Page(customer is not null ? $"Invoices for {customer.Name}" : age is { } bucket ? $"Money due, {Ageing.Names[bucket].ToLowerInvariant()}" : "Saved invoices",
            May(Permission.EditInvoices) ? InvoiceSection.Switch(home, newBill: false) : null, body);
        Load();
    }

    private void Paper(InvoiceRow? row)
    {
        if (row is null) { paper.Content = new TextBlock { Text = "Choose an invoice to see it here.", Style = Ui.Style("Body"), Margin = new Thickness(18) }; return; }
        if (!InvoiceActions.Try(home, () => Draw(store.Get(home.Session, row.Id)))) reload();
    }

    private void Draw(Invoice invoice)
    {
        bool May(Permission permission) => home.Session.Role.Allows(permission);
        var name = Ui.Stack(new TextBlock { Text = invoice.Number ?? "Draft", Style = Ui.Style("Heading") }, new TextBlock { Text = invoice.Customer.Name, Style = Ui.Style("Small"), FontSize = 13 });
        var amount = Ui.Stack(new TextBlock { Text = Money.Rupees(invoice.Totals.GrandTotal), Style = Ui.Style("Figure"), FontSize = 19, TextAlignment = TextAlignment.Right },
            new TextBlock { Text = invoice.Balance > 0 ? $"Balance {Money.Show(invoice.Balance)}" : invoice.Status == InvoiceStatus.Issued ? "Fully paid" : invoice.Status.ToString(), Style = Ui.Style("Small"), TextAlignment = TextAlignment.Right });
        var top = new DockPanel();
        DockPanel.SetDock(amount, Dock.Right);
        top.Children.Add(amount);
        top.Children.Add(name);
        var tools = new WrapPanel { Margin = new Thickness(-7, 6, 0, 0) };
        void Add(string glyph, string text, Action click) => tools.Children.Add(Ui.IconButton(glyph, text, "Quiet", click));
        Add(Glyph.View, "Open", () => home.Open("Invoices", new InvoicePage(home, invoice.Id)));
        if (invoice.Status != InvoiceStatus.Draft)
        {
            Add(Glyph.Print, "Print", () => InvoiceActions.Print(home, invoice));
            Add(Glyph.Pdf, "PDF", () => InvoiceActions.SavePdf(home, invoice));
        }
        if (invoice.Balance > 0 && May(Permission.RecordPayments)) Add(Glyph.Payment, "Payment", () => { if (RecordForms.Payment(home.Session, invoice.Id)) { reload(); home.Notify($"Payment saved for {invoice.Number}"); } });
        if (invoice.Status != InvoiceStatus.Cancelled && May(Permission.EditInvoices)) Add(Glyph.Edit, "Change", () => home.Open("Invoices", new InvoiceEditor(home, invoice)));
        var head = new Border { Child = Ui.Stack(top, tools), Padding = new Thickness(16, 11, 16, 7), BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(0, 0, 0, 1) };
        var panel = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);
        panel.Children.Add(InvoicePaper.Viewer(invoice));
        paper.Content = panel;
        Motion.Enter(panel, milliseconds: 120);
    }

    public static (string Name, DateOnly From, DateOnly To)[] Periods(DateOnly today)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        var quarter = new DateOnly(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
        var year = FinancialYear.Of(today);
        var last = new FinancialYear(year.StartYear - 1);
        return
        [
            ("This month", month, month.AddMonths(1).AddDays(-1)), ("Last month", month.AddMonths(-1), month.AddDays(-1)), ("This quarter", quarter, quarter.AddMonths(3).AddDays(-1)),
            ($"This year, {year.Label}", year.Start, year.End), ($"Last year, {last.Label}", last.Start, last.End),
        ];
    }
}

/// <summary>One invoice as it will be printed, with its payments and everything that can be done with it.</summary>
public sealed class InvoicePage : UserControl
{
    private readonly HomeView home;
    private readonly Invoices store = new(App.Db);
    private readonly long id;
    private Invoice invoice = null!;

    public InvoicePage(HomeView home, long id)
    {
        (this.home, this.id) = (home, id);
        Draw();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.P || Keyboard.Modifiers != ModifierKeys.Control || invoice.Status == InvoiceStatus.Draft) return;
            e.Handled = true;
            InvoiceActions.Print(home, invoice);
        };
    }

    private bool May(Permission permission) => home.Session.Role.Allows(permission);

    public void SaveAndPrint()
    {
        InvoiceActions.SavePdf(home, invoice);
        InvoiceActions.Print(home, invoice);
    }

    private void Draw(string? done = null)
    {
        invoice = store.Get(home.Session, id);
        var side = Ui.Sheet(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = Side() });
        (side.Width, side.Margin) = (322, new Thickness(14, 0, 0, 0));
        var body = new DockPanel();
        DockPanel.SetDock(side, Dock.Right);
        body.Children.Add(side);
        body.Children.Add(InvoicePaper.Viewer(invoice));
        var actions = new WrapPanel();
        void Add(string glyph, string text, string style, Action click, string? keys = null)
        {
            var button = Ui.IconButton(glyph, text, style, click, keys);
            button.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(button);
        }
        if (invoice.Status == InvoiceStatus.Draft)
        {
            if (May(Permission.EditInvoices))
            {
                Add(Glyph.Delete, "Delete draft", "Secondary", () => { if (InvoiceActions.Delete(home, id)) home.Open("Invoices", new InvoicesPage(home)); });
                Add(Glyph.Edit, "Continue this draft", "Primary", () => home.Open("Invoices", new InvoiceEditor(home, invoice)));
            }
        }
        else
        {
            if (invoice.Status == InvoiceStatus.Issued && May(Permission.EditInvoices)) Add(Glyph.Edit, "Change invoice", "Secondary", () => home.Open("Invoices", new InvoiceEditor(home, invoice)));
            if (invoice.Balance > 0 && May(Permission.RecordPayments)) Add(Glyph.Payment, "Record payment", "Secondary", () => { if (RecordForms.Payment(home.Session, id)) Draw("Payment saved"); });
            Add(Glyph.Pdf, "Save as PDF", "Secondary", () => InvoiceActions.SavePdf(home, invoice));
            Add(Glyph.Print, "Print", "Primary", () => InvoiceActions.Print(home, invoice), "Ctrl+P");
        }
        var back = Ui.Tool(Glyph.Back, "Back to the list", () => home.Open("Invoices", new InvoicesPage(home)));
        back.Margin = new Thickness(-8, 0, 6, 0);
        Content = Ui.Page(invoice.Number ?? "Draft invoice", actions, body, before: back, after: Ui.Tag(InvoicesPage.Show(invoice.Status, invoice.PaymentState)));
        if (done is not null) home.Notify(done);
    }

    private StackPanel Side()
    {
        var x = invoice;
        var panel = new StackPanel();
        List<(double, FrameworkElement)[]> rows = [[(1, Ui.Fact("Invoice total", Money.Rupees(x.Totals.GrandTotal), "Title"))]];
        if (x.Status == InvoiceStatus.Issued) rows.Add([(1, Ui.Fact("Received", Money.Show(x.Paid))), (1, Ui.Fact("Balance due", Money.Show(x.Balance), brush: x.Balance == 0 ? "SuccessInk" : x.PaymentState == PaymentState.Overdue ? "ErrorInk" : null))]);
        if (x.Status == InvoiceStatus.Cancelled) rows.Add([(1, Ui.Fact("Reason for cancelling", x.CancelReason ?? "", "Body"))]);
        rows.Add([(1, Ui.Fact("Customer", x.Customer.Name, note: string.Join("  ", new[] { x.Customer.Phone, x.Customer.Gstin }.Where(y => y.Length > 0))))]);
        rows.Add([(1, Ui.Fact("Invoice date", Ui.Date(x.Input.Date))), (1, Ui.Fact("Due date", x.Input.DueDate is { } due ? Ui.Date(due) : "Not set"))]);
        rows.Add([(1, Ui.Fact("Taxable value", Money.Show(x.Totals.Taxable))), (1, Ui.Fact(x.Supply == SupplyType.InterState ? "IGST" : "CGST and SGST", Money.Show(x.Totals.Tax)))]);
        rows.Add([(1, Ui.Fact("Work", x.Input.WorkType == WorkType.JobWork ? "Job work" : "Supply")), (1, Ui.Fact("PO number", x.Input.PoNumber.Length > 0 ? x.Input.PoNumber : "None"))]);
        var block = Ui.TitleBlock([.. rows]);
        block.BorderThickness = new Thickness(0);
        panel.Children.Add(block);

        var list = new StackPanel();
        foreach (var payment in store.Payments(home.Session, id))
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            if (!payment.Voided && May(Permission.CancelInvoices))
            {
                var cancel = Ui.Tool(Glyph.Ban, "Void this payment", () =>
                {
                    if (Reason("Void payment", "Void payment", $"The payment of {Money.Rupees(payment.Amount)} stays in the records, marked as void.", reason => store.VoidPayment(home.Session, payment.Id, reason))) Draw("Payment voided");
                });
                DockPanel.SetDock(cancel, Dock.Right);
                row.Children.Add(cancel);
            }
            row.Children.Add(Ui.Stack(new TextBlock { Text = $"{Money.Rupees(payment.Amount)}  {Reports.Show(payment.Method)}", Style = Ui.Style("Strong"), TextDecorations = payment.Voided ? TextDecorations.Strikethrough : null },
                new TextBlock { Text = string.Join(", ", new[] { Ui.Date(payment.PaidOn), payment.Reference, payment.Voided ? $"void: {payment.VoidReason}" : "" }.Where(y => y.Length > 0)), Style = Ui.Style("Small") }));
            list.Children.Add(row);
        }
        if (x.Status == InvoiceStatus.Issued) panel.Children.Add(Ui.Zone("Payments", null, list.Children.Count > 0 ? list : Ui.Text("None yet."), new Thickness(12, 11, 12, 4)));
        if (x.Status != InvoiceStatus.Draft && May(Permission.EditInvoices))
        {
            var more = Ui.Stack(Ui.IconButton(Glyph.Copy, "Copy to a new invoice", "Quiet", () => home.Open("Invoices", new InvoiceEditor(home, copy: x))));
            if (x.Status == InvoiceStatus.Issued && May(Permission.CancelInvoices)) more.Children.Add(Ui.IconButton(Glyph.Ban, "Cancel invoice", "Quiet", Cancel));
            if (store.WhyNotDelete(home.Session, id) is null)
            {
                var delete = Ui.IconButton(Glyph.Delete, "Delete invoice", "Quiet", () => { if (InvoiceActions.Delete(home, id)) home.Open("Invoices", new InvoicesPage(home)); });
                delete.Foreground = Ui.Brush("ErrorInk");
                more.Children.Add(delete);
            }
            foreach (Button button in more.Children) button.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(new Border { Child = more, Padding = new Thickness(5, 8, 5, 8), BorderBrush = Ui.Brush("LineSoft"), BorderThickness = new Thickness(0, 1, 0, 0) });
        }
        return panel;
    }

    private static bool Reason(string title, string action, string explanation, Action<string> work) => InvoiceActions.Reason(title, action, explanation, work);

    private void Cancel()
    {
        if (InvoiceActions.Cancel(home, invoice)) Draw();
    }
}

public sealed class ReportsPage : UserControl, IWide
{
    private static readonly (object? Value, string Name)[] Kinds =
    [
        (ReportKind.SalesRegister, "Sales register"), (ReportKind.GstByRate, "GST by rate"), (ReportKind.HsnSummary, "HSN and SAC summary"),
        (ReportKind.MonthlySales, "Monthly sales"), (ReportKind.CustomerBalances, "Customer balances today"), (ReportKind.PaymentsReceived, "Payments received"),
    ];

    private ReportTable? report;

    public ReportsPage(HomeView home, ReportKind first = ReportKind.SalesRegister)
    {
        var periods = InvoicesPage.Periods(App.Db.Today);
        var kind = new ChoiceField("Report", Kinds) { Value = first };
        var period = new ChoiceField("Period", [.. periods.Select((x, i) => ((object?)i, x.Name)), (null, "Other dates")]);
        var (from, to) = (new DateField("From", periods[0].From), new DateField("To", periods[0].To));
        var message = new Message { Margin = new Thickness(0, 0, 0, 12) };
        var body = new ContentControl { Focusable = false };
        var setting = false;
        static string Cell(object? value, ReportValue type) => value switch
        {
            null => "", decimal number => type == ReportValue.Money ? Money.Show(number) : Money.Plain(number), DateOnly date => Ui.Date(date), _ => value.ToString()!,
        };
        static Border Empty(string text) => new() { Padding = new Thickness(18), Child = Ui.Text(text) };
        void Load()
        {
            message.Clear();
            from.IsEnabled = to.IsEnabled = period.IsEnabled = !Equals(kind.Value, ReportKind.CustomerBalances);
            try
            {
                report = new Reports(App.Db).Run(home.Session, (ReportKind)kind.Value!, from.Required, to.Required);
                if (report.Rows.Count == 0) { body.Content = Empty("Nothing to show for these dates."); return; }
                var (columns, totals) = (report.Columns, report.Totals);
                var table = new Table<object?[]>(Kinds.First(x => Equals(x.Value, kind.Value)).Name, null, [.. columns.Select((column, i) => new Col<object?[]>(
                    column.Name, column.Name is "Customer" ? 0d : column.Value switch { ReportValue.Money => column.Name is "CGST" or "SGST" or "IGST" or "Round off" ? 92d : 108d, ReportValue.Text => column.Name is "GSTIN" or "Customers" or "Month" ? 152d : column.Name is "Date" or "Invoice" or "Status" ? 96d : 124d, _ => 92d },
                    row => Cell(row[i], column.Value), column.Value != ReportValue.Text, Build: row => new TextBlock
                    {
                        Text = Cell(row[i], column.Value), Style = Ui.Style(column.Value != ReportValue.Text ? "NumberCell" : "TextCell"), FontWeight = ReferenceEquals(row, totals) ? FontWeights.Bold : FontWeights.Normal,
                    }))]);
                table.Show(report.Rows.Append(totals));
                body.Content = table;
            }
            catch (BillingException problem)
            {
                report = null;
                body.Content = null;
                message.Error(problem.Message);
            }
        }
        kind.Changed += Load;
        period.Changed += () =>
        {
            if (period.Value is not int i) return;
            setting = true;
            (from.Value, to.Value) = (periods[i].From, periods[i].To);
            setting = false;
            Load();
        };
        void Typed() { if (!setting) { period.Value = null; Load(); } }
        from.Changed += Typed;
        to.Changed += Typed;
        var export = Ui.IconButton(Glyph.Export, "Export for Excel", "Secondary", () =>
        {
            if (report is null || report.Rows.Count == 0) { message.Error("There is nothing to export."); return; }
            var save = new SaveFileDialog { Filter = "CSV file for Excel|*.csv", FileName = $"{Kinds.First(x => Equals(x.Value, kind.Value)).Name} {from.Value:yyyy-MM-dd} to {to.Value:yyyy-MM-dd}.csv" };
            if (save.ShowDialog() != true) return;
            try
            {
                if (ProtectedPaths.Contains(save.FileName)) throw new BillingException("That folder belongs to the earlier billing software. Choose another one.");
                File.WriteAllText(save.FileName, report.ToCsv(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                home.Notify($"Saved as {save.FileName}");
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or BillingException) { message.Error(problem.Message); }
        });
        var filters = Ui.TitleBlock([(1.5, Ui.Bare(kind)), (1.2, Ui.Bare(period)), (0.9, Ui.Bare(from)), (0.9, Ui.Bare(to))]);
        Content = Ui.Page("Reports", export, CustomersPage.ListBody(filters, message, body, Ui.Text("Cancelled invoices and drafts are not counted. Check the figures with your accountant before filing GST returns.")));
        Load();
    }
}
