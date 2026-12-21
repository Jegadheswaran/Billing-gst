using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Billing.Core;
using Billing.Data;

namespace Billing.App;

/// <summary>Customers as accounts: what each was billed, what they owe, and their history beside the list.</summary>
public sealed class CustomersPage : UserControl, IWide
{
    private enum View { All, Owing, Overdue }

    private readonly HomeView home;
    private readonly ContentControl detail = new() { Focusable = false };
    private Action<long?> reload = _ => { };
    private long? shown;
    private bool MayEdit => home.Session.Role.Allows(Permission.ManageCatalogue);

    /// <param name="chosen">A customer to show first.</param>
    public CustomersPage(HomeView home, long? chosen = null)
    {
        this.home = home;
        var (insights, session) = (new Insights(App.Db), home.Session);
        var search = new TextField { Label = "Search name, phone, GSTIN or address" };
        var inactive = new CheckBox { Content = "Include inactive", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 11, 0, 0) };
        var view = View.All;
        var foot = new TextBlock { Style = Ui.Style("Small"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 10, 12, 10) };
        var table = new Table<CustomerAccount>("Customers", x => { if (MayEdit && RecordForms.Customer(session, x.Customer) is not null) reload(x.Customer.Id); },
        [
            new("Name", 0, x => x.Customer.Active ? x.Customer.Name : x.Customer.Name + " (inactive)", Sort: "Name", Strong: true), new("Phone", 104, x => x.Customer.Phone),
            new("Billed this year", 112, x => x.Billed == 0 ? "" : Money.Show(x.Billed), Right: true, Sort: "Billed"), new("Balance", 102, x => x.Balance == 0 ? "" : Money.Show(x.Balance), Right: true, Sort: "Balance", Strong: true),
            new("Last invoice", 98, x => x.LastInvoice is { } day ? Ui.Date(day) : "", Sort: "Date"),
        ]);
        table.SetSort("Name", false);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var counts = new Dictionary<View, TextBlock>();
        List<CustomerAccount> all = [];
        static bool Fits(CustomerAccount x, View view) => view switch { View.Owing => x.Balance > 0, View.Overdue => x.Overdue > 0, _ => true };
        void Arrange(long? keep)
        {
            var found = all.Where(x => Fits(x, view));
            IOrderedEnumerable<CustomerAccount> By<TKey>(Func<CustomerAccount, TKey> key, IComparer<TKey>? order = null) => table.Descending ? found.OrderByDescending(key, order) : found.OrderBy(key, order);
            var rows = (table.SortedBy switch { "Billed" => By(x => x.Billed), "Balance" => By(x => x.Balance), "Date" => By(x => x.LastInvoice ?? DateOnly.MinValue), _ => By(x => x.Customer.Name, StringComparer.CurrentCultureIgnoreCase) }).ThenBy(x => x.Customer.Name).ToList();
            var pick = rows.FirstOrDefault(x => x.Customer.Id == keep) ?? rows.FirstOrDefault();
            table.Show(rows, x => x.Customer.Id == pick?.Customer.Id);
            if (table.SelectedItem is { } row) table.ScrollIntoView(row);
            Describe(pick);
            foreach (var (key, label) in counts) label.Text = all.Count(x => Fits(x, key)) is > 0 and var n ? $"  {n}" : "";
            foot.Text = rows.Count == 0 ? (all.Count == 0 && search.Text.Length == 0 ? "No customers yet" : "No customers match") : $"{DashboardPage.Count(rows.Count, "customer")}. Billed this year {Money.Rupees(rows.Sum(x => x.Billed))}, balance {Money.Rupees(rows.Sum(x => x.Balance))}";
        }
        reload = keep => { all = insights.Accounts(session, search.Text, inactive.IsChecked == true); Arrange(keep ?? table.Selected?.Customer.Id); };
        foreach (var (key, name) in new[] { (View.All, "All"), (View.Owing, "With a balance"), (View.Overdue, "Overdue") })
        {
            var number = counts[key] = new TextBlock { Foreground = Ui.Brush("InkSoft"), FontWeight = FontWeights.Normal };
            var tab = new RadioButton { Style = Ui.Style("SubTab"), GroupName = "CustomerViews", IsChecked = key == View.All, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = name }, number } } };
            AutomationProperties.SetName(tab, $"Show {name.ToLowerInvariant()}");
            tab.Checked += (_, _) => { view = key; Arrange(table.Selected?.Customer.Id); };
            tabs.Children.Add(tab);
        }
        table.Sorted += () => Arrange(table.Selected?.Customer.Id);
        table.Chosen += x => { if (x is not null && x.Customer.Id != shown) Describe(x); };
        search.Box.TextChanged += (_, _) => reload(null);
        inactive.Click += (_, _) => reload(null);

        var filters = Ui.TitleBlock([(2.4, Ui.Find(search)), (1, inactive)]);
        filters.BorderThickness = new Thickness(0);
        var line = new Border { Child = foot, BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(0, 1, 0, 0) };
        var list = new DockPanel();
        DockPanel.SetDock(filters, Dock.Top);
        DockPanel.SetDock(line, Dock.Bottom);
        list.Children.Add(filters);
        list.Children.Add(line);
        list.Children.Add(table);
        var side = Ui.Sheet(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = detail });
        side.Margin = new Thickness(14, 0, 0, 0);
        var body = new DockPanel();
        DockPanel.SetDock(tabs, Dock.Top);
        DockPanel.SetDock(side, Dock.Right);
        body.Children.Add(tabs);
        body.Children.Add(side);
        body.Children.Add(Ui.Sheet(list));
        SizeChanged += (_, e) => side.Width = Math.Clamp(e.NewSize.Width * 0.32, 300, 440);
        var add = Ui.IconButton(Glyph.Add, "Add customer", "Secondary", () => { if (RecordForms.Customer(session, null) is { } saved) { search.Text = ""; reload(saved.Id); home.Notify($"{saved.Name} added"); } });
        Content = Ui.Page("Customers", MayEdit ? add : null, body);
        reload(chosen);
    }

    private void Describe(CustomerAccount? account)
    {
        shown = account?.Customer.Id;
        if (account is null)
        {
            detail.Content = new TextBlock { Text = "Add a customer once, and their address, GSTIN and state fill in on every bill.", Style = Ui.Style("Body"), Margin = new Thickness(18) };
            return;
        }
        var (x, session) = (account.Customer, home.Session);
        var panel = new StackPanel();
        var mark = new Notch { Background = Ui.Brush("Navy"), Cut = 10, Width = 44, Height = 44, VerticalAlignment = VerticalAlignment.Top, Child = new TextBlock { Text = Ui.Initials(x.Name), Style = Ui.Style("Heading"), Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var name = Ui.Stack(new TextBlock { Text = x.Name, Style = Ui.Style("Heading"), FontSize = 17 }, new TextBlock { Text = account.Invoices == 0 ? "No invoices yet" : $"{DashboardPage.Count(account.Invoices, "invoice")}, last on {Ui.Date(account.LastInvoice!.Value)}", Style = Ui.Style("Small") });
        name.Margin = new Thickness(12, 0, 0, 0);
        var head = new DockPanel { Margin = new Thickness(16, 14, 16, 8) };
        DockPanel.SetDock(mark, Dock.Left);
        head.Children.Add(mark);
        head.Children.Add(name);
        panel.Children.Add(head);

        var tools = new WrapPanel { Margin = new Thickness(9, 0, 9, 8) };
        void Add(string glyph, string text, Action click, string? label = null)
        {
            var button = Ui.IconButton(glyph, text, "Quiet", click);
            if (label is not null) AutomationProperties.SetName(button, label);
            tools.Children.Add(button);
        }
        if (x.Active && session.Role.Allows(Permission.EditInvoices)) Add(Glyph.Invoice, "Bill", () => home.Open("Invoices", new InvoiceEditor(home, customer: x)), "Bill this customer");
        if (account.Invoices > 0) Add(Glyph.View, "Invoices", () => home.Open("Invoices", new InvoicesPage(home, x)), "Invoices of this customer");
        if (MayEdit)
        {
            Add(Glyph.Edit, "Edit", () => { if (RecordForms.Customer(session, x) is not null) reload(x.Id); });
            Add(Glyph.Delete, "Delete", () =>
            {
                if (!Dialog.Confirm($"Delete {x.Name}? This cannot be undone.", "Delete customer", "Delete")) return;
                InvoiceActions.Try(home, () => { new Customers(App.Db).Delete(session, x.Id); reload(null); home.Notify($"{x.Name} deleted"); });
            });
        }
        panel.Children.Add(tools);

        static string Filled(string value) => value.Length == 0 ? "Not entered" : value;
        var block = Ui.TitleBlock(
            [(1, Ui.Fact("Phone", Filled(x.Phone))), (1.25, Ui.Fact("GSTIN", Filled(x.Gstin)))],
            [(1, Ui.Fact("State", Gst.States[x.StateCode])), (1.25, Ui.Fact("Email", Filled(x.Email)))],
            [(1, Ui.Fact("Address", Filled(x.Address.ReplaceLineEndings(", ")), "Body"))]);
        block.BorderThickness = new Thickness(0, 1, 0, 0);
        panel.Children.Add(block);
        if (x.Notes.Length > 0) panel.Children.Add(new TextBlock { Text = x.Notes, Style = Ui.Style("Body"), Margin = new Thickness(16, 10, 16, 0) });
        if (account.Invoices > 0) History(panel, account);
        detail.Content = panel;
        Motion.Enter(panel, milliseconds: 120);
    }

    private void History(StackPanel panel, CustomerAccount account)
    {
        var (x, session) = (account.Customer, home.Session);
        var (due, months) = new Insights(App.Db).Account(session, x.Id);
        var late = account.Overdue > 0 ? Ui.Tag("Overdue", $"Overdue {Money.Rupees(account.Overdue)}") : null;
        panel.Children.Add(Ui.Zone("Balance due", late, due.Total == 0 ? Ui.Text("Everything is paid.") : DashboardPage.Due(due, null), new Thickness(16, 12, 16, 6)));
        var chart = new MonthChart(months, quiet: true) { Height = 92 };
        chart.Opened += month => home.Open("Invoices", new InvoicesPage(home, x, from: month, to: month.AddMonths(1).AddDays(-1)));
        panel.Children.Add(Ui.Zone($"Billed in {FinancialYear.Of(App.Db.Today).Label}", new TextBlock { Text = Money.Rupees(account.Billed), Style = Ui.Style("Strong"), VerticalAlignment = VerticalAlignment.Center }, chart, new Thickness(16, 10, 16, 6)));
        var latest = new StackPanel { Margin = new Thickness(-6, 0, -6, 0) };
        foreach (var row in new Invoices(App.Db).Search(session, new InvoiceFilter(CustomerId: x.Id, Limit: 5)))
        {
            var open = new Button
            {
                Style = Ui.Style("RowButton"), Padding = new Thickness(6, 5, 6, 5),
                Content = Ui.Columns(6, (1, new TextBlock { Text = row.Number ?? "Draft", Style = Ui.Style("Strong") }), (1, new TextBlock { Text = Ui.Date(row.Date), Style = Ui.Style("Small"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }),
                    (1.1, new TextBlock { Text = Money.Show(row.Total), Style = Ui.Style("Strong"), FontWeight = FontWeights.Normal, TextAlignment = TextAlignment.Right }), (1.1, Ui.Tag(InvoicesPage.Show(row.Status, row.PaymentState)))),
            };
            AutomationProperties.SetName(open, $"Open {row.Number ?? "draft"}");
            open.Click += (_, _) => home.Open("Invoices", new InvoicePage(home, row.Id));
            latest.Children.Add(open);
        }
        panel.Children.Add(Ui.Zone("Latest invoices", null, latest, new Thickness(16, 10, 16, 14)));
    }

    /// <summary>Filters joined to the list, and what can be done with a row below.</summary>
    internal static DockPanel ListBody(Border filters, Message message, FrameworkElement table, FrameworkElement actions)
    {
        var sheet = new DockPanel();
        filters.BorderThickness = new Thickness(0);
        DockPanel.SetDock(filters, Dock.Top);
        sheet.Children.Add(filters);
        sheet.Children.Add(table);
        var body = new DockPanel();
        actions.Margin = new Thickness(0, 12, 0, 0);
        DockPanel.SetDock(message, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        body.Children.Add(message);
        body.Children.Add(actions);
        body.Children.Add(Ui.Sheet(sheet));
        return body;
    }
}

public sealed class ItemsPage : UserControl
{
    public ItemsPage(HomeView home, string text = "")
    {
        var (store, session) = (new Catalogue(App.Db), home.Session);
        var edit = session.Role.Allows(Permission.ManageCatalogue);
        var search = new TextField { Label = "Search name, description or HSN/SAC", Text = text };
        var unit = new ChoiceField("Charged by", [(null, "All"), .. RecordForms.Units(session).Select(x => ((object?)x, x))]);
        var inactive = new CheckBox { Content = "Include inactive", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 11, 0, 0) };
        var message = new Message();
        Table<Item> table = null!;
        void Load() => table.Show(store.Search(session, search.Text, includeInactive: inactive.IsChecked == true, limit: 1000).Where(x => unit.Value is null || x.Unit.Equals((string)unit.Value, StringComparison.OrdinalIgnoreCase)));
        void Edit(Item item) { if (edit && RecordForms.Item(session, item) is not null) Load(); }
        void With(Action<Item> act) { message.Clear(); if (table.Selected is { } x) act(x); else message.Error("Choose an item from the list first."); }
        table = new Table<Item>("Items", Edit,
        [
            new("Item", 0, x => (x.Active ? x.Name : x.Name + " (inactive)") + (x.Notes.Length > 0 ? ", " + x.Notes : ""), Build: x => Ui.Stack(
                new TextBlock { Text = x.Active ? x.Name : x.Name + " (inactive)", Style = Ui.Style("Strong"), TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = x.Notes, Style = Ui.Style("Small"), TextTrimming = TextTrimming.CharacterEllipsis, Visibility = x.Notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed })),
            new("Price", 120, x => Money.Show(x.Rate), Right: true, Strong: true), new("Charged by", 120, x => x.Unit), new("GST %", 74, x => Money.Plain(x.GstRate), Right: true),
            new("HSN/SAC", 96, x => x.HsnSac), new("Type", 84, x => x.Kind == ItemKind.Service ? "Service" : "Goods"),
        ]);
        var actions = edit
            ? Ui.Row(8, Ui.IconButton(Glyph.Edit, "Edit", "Secondary", () => With(Edit)), Ui.IconButton(Glyph.Delete, "Delete", "Secondary", () => With(x =>
            {
                if (!Dialog.Confirm($"Delete {x.Name}? Invoices already made keep their details.", "Delete item", "Delete")) return;
                try { store.Delete(session, x.Id); Load(); home.Notify($"{x.Name} deleted"); } catch (BillingException problem) { message.Error(problem.Message); }
            })))
            : Ui.Row(0);
        search.Box.TextChanged += (_, _) => Load();
        unit.Changed += Load;
        inactive.Click += (_, _) => Load();
        var add = Ui.IconButton(Glyph.Add, "Add item", "Primary", () => { if (RecordForms.Item(session, null) is { } saved) { Load(); home.Notify($"{saved.Name} added"); } });
        Content = Ui.Page("Items", edit ? add : null, CustomersPage.ListBody(Ui.TitleBlock([(2, Ui.Find(search)), (1.2, Ui.Bare(unit)), (1, inactive)]), message, table, actions));
        Load();
    }
}
