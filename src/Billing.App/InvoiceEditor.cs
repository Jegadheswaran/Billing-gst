using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Billing.Core;
using Billing.Data;

namespace Billing.App;

/// <summary>One item on the bill: a row of the item table. Quantity, price and tax can be changed here for this bill alone.</summary>
public sealed class LineEditor
{
    /// <summary>Column widths with room, and on a small window. 0 takes the rest.</summary>
    private static readonly (string Name, double Wide, double Compact, bool Right)[] Layout =
        [("", 30, 24, false), ("Item", 0, 0, false), ("HSN/SAC", 78, 70, false), ("Quantity", 80, 66, true), ("Unit", 92, 78, false), ("Price (₹)", 96, 80, true), ("Disc %", 58, 52, true), ("GST %", 58, 54, true), ("Amount", 108, 90, true), ("", 34, 28, false)];

    private readonly TextBox name, details, hsn, quantity, rate, discount, gst;
    private readonly ComboBox unit = new() { Style = Ui.Style("BareList"), MinHeight = 34, Padding = new Thickness(6, 0, 18, 0), FontSize = 13.5, BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent };
    private readonly TextBlock amount = new() { Style = Ui.Style("NumberCell"), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Ink"), Margin = new Thickness(0, 0, 6, 0) };
    private readonly TextBlock position = new() { Style = Ui.Style("Small"), TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 9, 0, 0) };
    private readonly TextBlock made = new() { Style = Ui.Style("Small"), Margin = new Thickness(8, 0, 4, 6), Visibility = Visibility.Collapsed, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel item;
    private readonly Grid cells;
    private long? itemId;
    private InvoiceLine? earlier; // part number, material and sizes of an invoice made before these were removed: kept as they were

    public Border Row { get; }
    public event Action? Changed;
    public event Action? Removed;
    public event Action? Finished;

    public LineEditor(IReadOnlyList<string> units, int number)
    {
        TextBox Box(string label, bool right = true, int max = 14, bool numeric = true)
        {
            var box = new TextBox { Style = Ui.Style("GridInput"), MaxLength = max, TextAlignment = right ? TextAlignment.Right : TextAlignment.Left };
            AutomationProperties.SetName(box, $"Line {number} {label}");
            box.TextChanged += (_, _) =>
            {
                if (numeric) Mark(box);
                Changed?.Invoke();
            };
            box.GotKeyboardFocus += (_, _) => box.SelectAll();
            return box;
        }
        (name, hsn, quantity, rate, discount, gst) = (Box("item name", false, 300, false), Box("HSN or SAC", false, 8, false), Box("quantity"), Box("price"), Box("discount percent", max: 6), Box("GST percent", max: 6));
        details = Box("description", false, 300, false);
        (details.FontSize, details.Foreground, details.MinHeight, details.Padding) = (12.5, Ui.Brush("InkSoft"), 24, new Thickness(details.Padding.Left, 0, details.Padding.Right, 2));
        name.FontWeight = FontWeights.SemiBold;
        var hint = new TextBlock { Text = "Description, if any", Style = Ui.Style("Small"), Foreground = Ui.Brush("Line"), IsHitTestVisible = false, Margin = new Thickness(10, 3, 0, 0) };
        void Hint() => hint.Visibility = details.Text.Length == 0 && !details.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
        details.TextChanged += (_, _) => Hint();
        details.GotKeyboardFocus += (_, _) => Hint();
        details.LostKeyboardFocus += (_, _) => Hint();
        item = Ui.Stack(name, new Grid { Children = { details, hint } }, made);
        unit.ItemsSource = units;
        unit.SelectedIndex = 0;
        AutomationProperties.SetName(unit, $"Line {number} unit");
        unit.SelectionChanged += (_, _) => Changed?.Invoke();
        var remove = Ui.Tool(Glyph.Delete, $"Remove line {number} from this bill", () => Removed?.Invoke());
        (remove.MinWidth, remove.Padding, remove.VerticalAlignment, ((TextBlock)remove.Content).FontSize) = (24, new Thickness(0), VerticalAlignment.Top, 12.5);
        remove.Margin = new Thickness(0, 5, 0, 0);
        remove.ToolTip = "Remove from this bill";

        cells = Cells([position, item, hsn, quantity, unit, rate, discount, gst, amount, remove]);
        foreach (var cell in new FrameworkElement[] { hsn, quantity, unit, rate, discount, gst }) cell.VerticalAlignment = VerticalAlignment.Top;
        amount.VerticalAlignment = VerticalAlignment.Top;
        amount.Margin = new Thickness(0, 9, 6, 0);
        Row = new Border { Child = cells, BorderBrush = Ui.Brush("LineSoft"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 3, 0, 3), Background = Brushes.Transparent };
        Row.MouseEnter += (_, _) => { if (!Row.IsKeyboardFocusWithin) Row.Background = Ui.Brush("Surface"); };
        Row.MouseLeave += (_, _) => { if (!Row.IsKeyboardFocusWithin) Row.Background = Brushes.Transparent; };
        Row.IsKeyboardFocusWithinChanged += (_, _) => (Row.Background, position.Foreground) = Row.IsKeyboardFocusWithin ? (Ui.Brush("Wash"), Ui.Brush("Royal")) : (Brushes.Transparent, Ui.Brush("InkSoft"));
        // Enter moves along the line. After the last cell it goes back to the item search, ready for the next item.
        Row.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.Handled || e.OriginalSource is not TextBox box) return;
            e.Handled = true;
            if (box == gst) Finished?.Invoke(); else box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        };
        Number(number);
    }

    public static Grid Headings()
    {
        var grid = Cells([.. Layout.Select(x => (UIElement)new TextBlock { Text = x.Name, Style = Ui.Style("Small"), FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextAlignment = x.Right ? TextAlignment.Right : TextAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, x.Name == "Amount" ? 6 : 7, 0) })]);
        (grid.Height, grid.Background) = (32, Ui.Brush("Surface"));
        return grid;
    }

    private static Grid Cells(IReadOnlyList<UIElement> children)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < Layout.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(children[i], i);
            grid.Children.Add(children[i]);
        }
        Fit(grid, compact: false);
        return grid;
    }

    public static void Fit(Grid grid, bool compact)
    {
        for (var i = 0; i < Layout.Length; i++) grid.ColumnDefinitions[i].Width = Layout[i].Wide == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(compact ? Layout[i].Compact : Layout[i].Wide);
    }

    /// <summary>On a small window the item has a row of its own, and the figures go below it.</summary>
    public void Fit(bool compact)
    {
        Fit(cells, compact);
        Grid.SetColumnSpan(item, compact ? 8 : 1);
        foreach (var figure in new FrameworkElement[] { hsn, quantity, unit, rate, discount, gst, amount }) Grid.SetRow(figure, compact ? 1 : 0);
    }

    public void Number(int number) => position.Text = number.ToString();

    /// <summary>A number that cannot be read is shown at once, before saving.</summary>
    internal static void Mark(TextBox box)
    {
        try
        {
            Ui.NumberOrNull(box.Text, "");
            box.ClearValue(Control.BackgroundProperty);
            box.ToolTip = null;
        }
        catch (BillingException) { (box.Background, box.ToolTip) = (Ui.Brush("ErrorFill"), "Enter a number"); }
    }

    /// <summary>A saved item, with the price for this bill. The saved item itself is not changed.</summary>
    public void Fill(Item chosen, decimal quantity, decimal price)
    {
        itemId = chosen.Id;
        (name.Text, details.Text, hsn.Text, gst.Text, unit.SelectedItem) = (chosen.Name, chosen.Notes, chosen.HsnSac, Money.Plain(chosen.GstRate), chosen.Unit);
        (this.quantity.Text, rate.Text) = (Money.Plain(quantity), Money.Plain(price));
    }

    /// <summary>Something not in the item list, for this bill only. Tax and unit follow the line above, if any.</summary>
    public void Fill(string typed, decimal quantity, decimal price, LineEditor? above)
    {
        (name.Text, this.quantity.Text, rate.Text) = (typed.Trim(), Money.Plain(quantity), Money.Plain(price));
        (hsn.Text, gst.Text, unit.SelectedItem) = above is null ? ("", "18", "piece") : (above.hsn.Text, above.gst.Text, above.unit.SelectedItem);
    }

    public void Load(InvoiceLine x)
    {
        (itemId, earlier) = (x.ItemId, x);
        (name.Text, details.Text, hsn.Text, quantity.Text, unit.SelectedItem, rate.Text) = (x.Description, x.Details, x.HsnSac, Money.Plain(x.Quantity), x.Unit, Money.Plain(x.Rate));
        (discount.Text, gst.Text) = (x.DiscountPercent == 0 ? "" : Money.Plain(x.DiscountPercent), Money.Plain(x.GstRate));
        static string Size(decimal? value) => value is { } size ? Money.Plain(size) : "";
        var sizes = x.Length > 0 && x.Width > 0 ? $"{Size(x.Length)} × {Size(x.Width)}{(x.Thickness > 0 ? " × " + Size(x.Thickness) : "")} mm" : x.Thickness > 0 ? $"{Size(x.Thickness)} mm thick" : "";
        var parts = new[] { x.PartNumber.Length > 0 ? "Part " + x.PartNumber : "", x.Material, sizes }.Where(y => y.Length > 0).ToList();
        (made.Text, made.Visibility, made.ToolTip) = (string.Join(", ", parts), parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed, "Entered when this invoice was made. It is kept and printed.");
    }

    public void FocusQuantity() => quantity.Focus();

    /// <summary>The amounts so far, or null while the line is incomplete.</summary>
    public LineInput? Draft()
    {
        try
        {
            return new LineInput(Ui.Number(quantity.Text, ""), Ui.Number(rate.Text, ""), Ui.NumberOrNull(gst.Text, "") ?? 0, Ui.NumberOrNull(discount.Text, "") ?? 0) is { Quantity: > 0, Rate: >= 0 } line ? line : null;
        }
        catch (BillingException) { return null; }
    }

    public void ShowAmount(LineResult? result) => amount.Text = result is null ? "" : Money.Show(result.Gross - result.LineDiscount);

    public InvoiceLine Read(int number)
    {
        string Name(string field) => $"Line {number}, {field}";
        if (name.Text.Trim().Length == 0) throw new BillingException($"Line {number}: enter the item name.");
        var x = earlier;
        return new InvoiceLine(name.Text, (string)unit.SelectedItem, Ui.Number(quantity.Text, Name("quantity")), Ui.Number(rate.Text, Name("price")), Ui.Number(gst.Text, Name("GST %")),
            Ui.NumberOrNull(discount.Text, Name("discount")) ?? 0, hsn.Text, itemId, x?.PartNumber ?? "", x?.Material ?? "", x?.Thickness, x?.Length, x?.Width, details.Text);
    }
}

/// <summary>
/// The New Bill workspace, also used to change a draft or an issued invoice. Top to bottom: who the bill is for, the invoice details,
/// the item search with its table, and notes. The total and the save buttons stay in view on the right.
/// </summary>
public sealed class InvoiceEditor : UserControl, IUnsaved, IWide
{
    private readonly HomeView home;
    private readonly Invoice? existing;
    private readonly Invoices invoices = new(App.Db);
    private readonly Catalogue catalogue = new(App.Db);
    private readonly string token = Guid.NewGuid().ToString(), paymentToken = Guid.NewGuid().ToString();
    private readonly List<string> units;
    private readonly Company company = new CompanyStore(App.Db).Get();
    private readonly SuggestBox customerBox, itemBox;
    private readonly ContentControl customerDetail = new() { Focusable = false };
    private readonly Segments customerMode;
    private readonly Border chooseCustomer, newCustomer;
    private readonly TextField newName = new() { Label = "Customer name", MaxLength = 160 }, newPhone = new() { Label = "Phone", MaxLength = 20 }, newEmail = new() { Label = "Email, if any", MaxLength = 120 },
        newGstin = new() { Label = "GSTIN, if registered", MaxLength = 15 }, newAddress = new() { Label = "Address", MaxLength = 400 };
    private readonly StateField newState = new() { Label = "State" };
    private readonly TextField itemQuantity = new() { Label = "Quantity", MaxLength = 12, Text = "1" }, itemPrice = new() { Label = "Price for this bill (₹)", MaxLength = 14 };
    private readonly TextBlock itemNote = new() { Style = Ui.Style("Small"), TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
    private readonly DateField date, due;
    private readonly Segments work, pricing, discountType;
    private readonly StateField place = new() { Label = "Place of supply" };
    private readonly TextField number = new() { Label = "Invoice number", MaxLength = 16 }, po = new() { Label = "PO number", MaxLength = 60 }, vehicle = new() { Label = "Vehicle number", MaxLength = 30 }, discount = new() { Label = "Discount", MaxLength = 14 };
    private readonly TextField notes = new() { Label = "Notes printed on the invoice", Multiline = true, MaxLength = 600 };
    private readonly CheckBox round = new() { Content = "Round to the nearest rupee", IsChecked = true, Margin = new Thickness(0, 4, 0, 2) };
    private readonly TextField received = new() { Label = "Amount received (₹)", MaxLength = 14 }, reference = new() { Label = "Reference", MaxLength = 80 };
    private readonly ChoiceField method = new("Paid by", [.. Enum.GetValues<PaymentMethod>().Select(x => ((object?)x, Reports.Show(x)))]);
    private readonly StackPanel breakdown = new() { Margin = new Thickness(12, 10, 12, 8) };
    private readonly TextBlock total = new() { Style = Ui.Style("Title"), FontSize = 31, Foreground = Brushes.White, TextWrapping = TextWrapping.NoWrap }, balance = new() { Style = Ui.Style("Small"), Foreground = Ui.Brush("NavyText") };
    private readonly TextBlock itemCount = new() { Style = Ui.Style("Small"), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel rows = new();
    private readonly Border empty;
    private readonly Grid headings = LineEditor.Headings();
    private readonly List<LineEditor> lines = [];
    private readonly Message message = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly string offered;
    private Item? picked;
    private Customer? customer;
    private InvoiceTotals? result;
    private readonly Action<bool> fitBar;
    private bool ready, changed, compact;
    private int made;

    public bool HasUnsavedWork => changed;
    private bool Issued => existing?.Status == InvoiceStatus.Issued;
    private bool Adding => Equals(customerMode.Value, true);

    /// <param name="existing">The draft or invoice to change.</param>
    /// <param name="copy">An invoice whose contents start a new one.</param>
    /// <param name="customer">Chosen already when the invoice is started from a customer.</param>
    public InvoiceEditor(HomeView home, Invoice? existing = null, Invoice? copy = null, Customer? customer = null)
    {
        (this.home, this.existing) = (home, existing);
        var session = home.Session;
        units = RecordForms.Units(session);
        var customers = new Customers(App.Db);
        customerBox = new SuggestBox("Choose customer", text => customers.Search(session, text, limit: 300).Select(x => ((object)x, x.Name, string.Join("   ", new[] { x.Phone, x.Gstin, x.Address.ReplaceLineEndings(" ") }.Where(y => y.Length > 0)))), dropdown: true);
        customerBox.Chosen += x => { Pick((Customer)x); itemBox!.Box.Focus(); };
        customerBox.Box.TextChanged += (_, _) => { if (this.customer is not null && customerBox.Text != this.customer.Name) { this.customer = null; Describe(); } Touch(); };
        (customerBox.Box.FontSize, customerBox.Box.Height) = (15, 42);
        itemBox = new SuggestBox("Item name", text => catalogue.Search(session, text, limit: 500).Select(x => ((object)x, x.Name,
            $"₹{Money.Show(x.Rate)} for each {x.Unit}   GST {Money.Plain(x.GstRate)}%{(x.Notes.Length > 0 ? "   " + x.Notes : "")}")), dropdown: true);
        (itemBox.Box.FontSize, itemBox.Box.Height) = (15, 42);
        itemBox.Chosen += x => Choose((Item)x);
        itemBox.Box.TextChanged += (_, _) => { if (picked is not null && !string.Equals(itemBox.Text.Trim(), picked.Name, StringComparison.OrdinalIgnoreCase)) picked = null; Explain(); };
        (date, due) = (new DateField("Invoice date", App.Db.Today), new DateField("Due date, if any"));
        work = new Segments("Work", (WorkType.JobWork, "Job work"), (WorkType.Supply, "Supply"));
        pricing = new Segments("Prices are", (PricingMode.GstExtra, "Before GST"), (PricingMode.GstIncluded, "With GST"));
        discountType = new Segments("Discount as", (DiscountType.Percent, "%"), (DiscountType.Amount, "₹"));
        customerMode = new Segments("Customer", (false, "Existing customer"), (true, "New customer"));
        foreach (var field in new[] { work, pricing, discountType }) field.Changed += Touch;
        foreach (var field in new[] { date, due }) field.Changed += Touch;
        foreach (var field in new[] { number, po, vehicle, discount, notes, received, reference, newName, newPhone, newEmail, newGstin, newAddress }) field.Box.TextChanged += (_, _) => Touch();
        foreach (var field in new[] { discount, received, itemQuantity, itemPrice }) field.Box.TextChanged += (_, _) => LineEditor.Mark(field.Box);
        place.Changed += (_, _) => Touch();
        newState.Changed += (_, _) => { if (Adding) place.Code = newState.Code; Touch(); };
        newGstin.Box.TextChanged += (_, _) => { var typed = Gst.NormaliseGstin(newGstin.Text); if (typed.Length > 0 && Gst.CheckGstin(newGstin.Text) is null) newState.Code = typed[..2]; };
        round.Click += (_, _) => Touch();
        method.Changed += Touch;

        var (format, next) = new CompanyStore(App.Db).Numbering();
        offered = existing?.Number ?? format.Format(App.Db.Today, next);
        number.Text = offered;
        number.Box.IsReadOnly = Issued;
        if (Issued) number.Box.ToolTip = "An issued invoice keeps its number";
        notes.Box.Height = 46;

        // 1. Customer
        var addNew = Ui.IconButton(Glyph.Add, "Add new customer", "Secondary", () => { customerMode.Value = true; if (newName.Text.Length == 0 && this.customer is null) newName.Text = customerBox.Text.Trim(); newName.FocusBox(); });
        addNew.VerticalAlignment = VerticalAlignment.Bottom;
        var pick = new DockPanel();
        DockPanel.SetDock(addNew, Dock.Right);
        addNew.Margin = new Thickness(12, 0, 0, 0);
        pick.Children.Add(addNew);
        customerBox.Margin = new Thickness(0);
        pick.Children.Add(customerBox);
        chooseCustomer = new Border { Child = Ui.Stack(pick, customerDetail) };
        newAddress.Box.AcceptsReturn = true;
        newAddress.Box.TextWrapping = TextWrapping.Wrap;
        newAddress.Box.Height = 52;
        newCustomer = new Border
        {
            Visibility = Visibility.Collapsed,
            Child = Ui.Stack(Ui.Columns(14, (1.5, newName), (1, newPhone), (1.2, newEmail)), Ui.Columns(14, (1, newGstin), (1, newState), (1.7, newAddress)),
                Ui.Text("The customer is saved with the bill, and offered on every bill after it.", "Small")),
        };
        customerMode.Changed += () =>
        {
            Motion.Unfold(chooseCustomer, !Adding);
            Motion.Unfold(newCustomer, Adding);
            if (Adding) place.Code = newState.Code; else if (this.customer is not null) place.Code = this.customer.StateCode;
            Touch();
        };
        ((FrameworkElement)customerMode.Children[0]).Visibility = Visibility.Collapsed;
        customerMode.Width = 330;
        customerMode.HorizontalAlignment = HorizontalAlignment.Left;
        var customerSheet = Section("1", "Customer", "Who the bill is for", customerMode, Ui.Stack(chooseCustomer, newCustomer));

        // 2. Invoice details
        var block = Ui.TitleBlock(
            [(1.1, Ui.Bare(number)), (1, Ui.Bare(date)), (1, Ui.Bare(due)), (1.3, work)],
            [(1.3, Ui.Bare(place)), (1, Ui.Bare(po)), (1, Ui.Bare(vehicle))]);
        var detailsSheet = Section("2", "Invoice details", null, null, block, new Thickness(18, 12, 18, 16));

        // 3. Items
        var addItem = Ui.IconButton(Glyph.Add, "Add to bill", "Primary", AddPicked, "Enter");
        (addItem.VerticalAlignment, addItem.MinHeight) = (VerticalAlignment.Bottom, 42);
        foreach (var box in new[] { itemQuantity.Box, itemPrice.Box }) (box.Height, box.FontSize, box.TextAlignment) = (42, 15, TextAlignment.Right);
        foreach (var field in new FrameworkElement[] { itemQuantity, itemPrice }) field.Margin = new Thickness(0);
        itemBox.Margin = new Thickness(0);
        // Side by side with room; on a small window the item name has a row of its own, so no label or button is cut.
        var bar = new Grid();
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        FrameworkElement[] parts = [itemBox, itemQuantity, itemPrice, addItem];
        foreach (var part in parts) { bar.ColumnDefinitions.Add(new ColumnDefinition()); bar.Children.Add(part); }
        fitBar = small =>
        {
            double[] widths = small ? [1, 1, 1, 0] : [3, 0.85, 1.15, 0.95];
            for (var i = 0; i < 4; i++) bar.ColumnDefinitions[i].Width = new GridLength(widths[i], GridUnitType.Star);
            Grid.SetColumnSpan(itemBox, small ? 3 : 1);
            for (var i = 0; i < 4; i++)
            {
                var (row, column) = small ? (i == 0 ? 0 : 1, i == 0 ? 0 : i - 1) : (0, i);
                Grid.SetRow(parts[i], row);
                Grid.SetColumn(parts[i], column);
                parts[i].Margin = new Thickness(0, small && i > 0 ? 10 : 0, (small ? i is 1 or 2 : i < 3) ? 12 : 0, 0);
            }
        };
        fitBar(false);
        foreach (var box in new[] { itemBox.Box, itemQuantity.Box, itemPrice.Box })
            box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || (box == itemBox.Box && itemBox.IsOffering)) return;
                e.Handled = true;
                if (box == itemBox.Box && picked is not null) { itemQuantity.FocusBox(); return; }
                AddPicked();
            };
        var newItem = Ui.Button("Save it as an item", "Link", () =>
        {
            if (RecordForms.Item(home.Session, null, itemBox.Text.Trim()) is { } saved) { itemBox.Text = saved.Name; Choose(saved); }
        });
        newItem.Visibility = Visibility.Collapsed;
        itemNote.Tag = newItem;
        var noteRow = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
        DockPanel.SetDock(newItem, Dock.Right);
        noteRow.Children.Add(newItem);
        noteRow.Children.Add(itemNote);
        var finder = new Border { Background = Ui.Brush("Surface"), BorderBrush = Ui.Brush("LineSoft"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(18, 12, 18, 12), Child = Ui.Stack(bar, noteRow) };
        empty = new Border
        {
            Padding = new Thickness(18, 22, 18, 24),
            Child = Ui.Stack(new TextBlock { Text = "No items on this bill yet", Style = Ui.Style("Strong"), HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Click Item name to see your saved items, or type to search. Then press Add to bill.", Style = Ui.Style("Small"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) }),
        };
        var itemsHead = new DockPanel { Margin = new Thickness(18, 13, 18, 10) };
        DockPanel.SetDock(itemCount, Dock.Right);
        itemsHead.Children.Add(itemCount);
        itemsHead.Children.Add(Heading("3", "Items", null));
        var itemsSheet = Ui.Sheet(Ui.Stack(itemsHead, finder, headings, new Border { Height = 1, Background = Ui.Brush("LineMid") }, empty, rows));
        itemsSheet.Margin = new Thickness(0, 0, 0, 12);

        var left = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Padding = new Thickness(0, 0, 8, 4), Content = Ui.Stack(customerSheet, detailsSheet, itemsSheet, Ui.TitleBlock([(1, Ui.Bare(notes))])) };
        var side = Side();
        var body = new DockPanel();
        DockPanel.SetDock(side, Dock.Right);
        body.Children.Add(side);
        body.Children.Add(left);
        var title = Issued ? $"Change {existing!.Number}" : existing is null ? "New bill" : "Change draft";
        Content = Ui.Page(title, existing is null ? InvoiceSection.Switch(home, newBill: true) : null, body);
        SizeChanged += (_, e) =>
        {
            var small = e.NewSize.Width < 1120;
            side.Width = small ? 272 : 312;
            if (small == compact) return;
            compact = small;
            LineEditor.Fit(headings, small);
            fitBar(small);
            foreach (var line in lines) line.Fit(small);
        };
        PreviewKeyDown += (_, e) =>
        {
            Action? act = (e.Key, Keyboard.Modifiers) switch { (Key.S, ModifierKeys.Control) => () => Save(issue: true), (Key.P, ModifierKeys.Control) => Preview, (Key.F11, ModifierKeys.None) => () => Save(issue: true, print: true), _ => null };
            if (act is null) return;
            e.Handled = true;
            act();
        };

        if ((existing ?? copy) is { } source) Load(source, keepDates: existing is not null);
        if (customer is not null) Pick(customer); else Describe();
        Explain();
        Count();
        ready = true;
        Recalculate();
        Loaded += (_, _) => Dispatcher.BeginInvoke(() => { if (this.customer is null) customerBox.Box.Focus(); else itemBox.Box.Focus(); }, DispatcherPriority.Input);
    }

    private static StackPanel Heading(string step, string title, string? note)
    {
        var mark = new Notch { Width = 26, Height = 26, Cut = 6, Background = Ui.Brush("Navy"), Child = new TextBlock { Text = step, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { mark, new TextBlock { Text = title, Style = Ui.Style("Heading"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } } };
        if (note is not null) row.Children.Add(new TextBlock { Text = note, Style = Ui.Style("Small"), Margin = new Thickness(12, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    /// <summary>A numbered part of the bill, so the order of work reads from top to bottom.</summary>
    private static Border Section(string step, string title, string? note, FrameworkElement? action, UIElement body, Thickness? padding = null)
    {
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (action is not null) { DockPanel.SetDock(action, Dock.Right); top.Children.Add(action); }
        top.Children.Add(Heading(step, title, note));
        var zone = new DockPanel { Margin = padding ?? new Thickness(18, 13, 18, 16) };
        DockPanel.SetDock(top, Dock.Top);
        zone.Children.Add(top);
        zone.Children.Add(body);
        var sheet = Ui.Sheet(zone);
        sheet.Margin = new Thickness(0, 0, 0, 12);
        return sheet;
    }

    /// <summary>The summary: the total on top and the save buttons below are always in view.</summary>
    private Border Side()
    {
        var panel = new DockPanel();
        var top = new Notch { Background = Ui.Brush("Navy"), Cut = 18, Child = Ui.Stack(new TextBlock { Text = "Invoice total", Foreground = Ui.Brush("NavyText"), FontSize = 12.5 }, new Viewbox { Child = total, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, MaxHeight = 40 }, balance) };
        ((FrameworkElement)top.Child).Margin = new Thickness(12, 9, 12, 12);
        AutomationProperties.SetLiveSetting(total, AutomationLiveSetting.Polite);
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);

        var save = Ui.IconButton(Glyph.Save, Issued ? "Save changes" : "Save invoice", "Primary", () => Save(issue: true), "Ctrl+S");
        var print = Ui.IconButton(Glyph.Print, "Save and print", "Secondary", () => Save(issue: true, print: true), "F11. Saves the PDF and opens the printer choice");
        var preview = Ui.IconButton(Glyph.View, "Preview", "Quiet", Preview, "Ctrl+P");
        var buttons = Ui.Stack(message, save, print);
        print.Margin = new Thickness(0, 8, 0, 4);
        if (Issued) buttons.Children.Add(preview);
        else buttons.Children.Add(Ui.Columns(4, (1, preview), (1.3, Ui.IconButton(Glyph.Edit, "Save as draft", "Quiet", () => Save(issue: false), "A draft has no number yet"))));
        var foot = new Border { Child = buttons, Padding = new Thickness(12, 12, 12, 8), BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(0, 1, 0, 0) };
        DockPanel.SetDock(foot, Dock.Bottom);
        panel.Children.Add(foot);

        var full = Ui.Button("Full amount", "Link", () => { if (result is not null) received.Text = Money.Plain(result.GrandTotal); });
        full.HorizontalAlignment = HorizontalAlignment.Right;
        full.Margin = new Thickness(0, -4, 0, -4);
        var options = Ui.TitleBlock([(1, pricing)], [(1, discountType), (1.1, Ui.Bare(discount))], [(1, round)]);
        options.BorderThickness = new Thickness(0, 1, 0, 0);
        var middle = Ui.Stack(breakdown, options);
        if (!Issued)
        {
            var payment = Ui.TitleBlock([(1.2, Ui.Bare(received)), (1, Ui.Bare(method))], [(1, Ui.Bare(reference))]);
            payment.BorderThickness = new Thickness(0, 1, 0, 0);
            var title = new DockPanel { Margin = new Thickness(12, 10, 12, 6) };
            DockPanel.SetDock(full, Dock.Right);
            title.Children.Add(full);
            title.Children.Add(new TextBlock { Text = "Payment with this bill", Style = Ui.Style("Heading"), FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center });
            middle.Children.Add(title);
            middle.Children.Add(payment);
        }
        panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = middle });
        var sheet = Ui.Sheet(panel);
        sheet.Margin = new Thickness(8, 0, 0, 0);
        return sheet;
    }

    private void Load(Invoice source, bool keepDates)
    {
        var x = source.Input;
        // The current record of the customer, because it may have been corrected since.
        customer = new Customers(App.Db).Search(home.Session, source.Customer.Name, includeInactive: true, limit: 500).FirstOrDefault(y => y.Id == x.CustomerId) ?? source.Customer;
        customerBox.Text = customer.Name;
        if (keepDates) (date.Value, due.Value) = (x.Date, x.DueDate);
        (work.Value, place.Code, pricing.Value, discountType.Value, round.IsChecked) = (x.WorkType, x.PlaceOfSupply!, x.Pricing, x.DiscountType, x.RoundToRupee);
        (po.Text, vehicle.Text, notes.Text, discount.Text) = (x.PoNumber, x.VehicleNumber, x.Notes, x.DiscountValue == 0 ? "" : Money.Plain(x.DiscountValue));
        foreach (var line in x.Lines) AddLine(focus: false).Load(line);
    }

    /// <summary>The chosen customer in full: phone, email, GSTIN, state and address, and what they already owe.</summary>
    private void Describe()
    {
        if (customer is not { } x)
        {
            customerDetail.Content = new TextBlock { Text = "Click the box to see all your customers, or type a name, phone number or GSTIN. For someone new, use Add new customer.", Style = Ui.Style("Small"), Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
            return;
        }
        static FrameworkElement Fact(string label, string value) => Ui.Fact(label, value.Length > 0 ? value : "Not given", value.Length > 0 ? "Body" : "Small");
        var facts = Ui.TitleBlock([(1, Fact("Phone", x.Phone)), (1.3, Fact("Email", x.Email)), (1.2, Fact("GSTIN", x.Gstin)), (1, Fact("State", Gst.States.TryGetValue(x.StateCode, out var state) ? state : x.StateCode))],
            [(1, Fact("Address", x.Address.ReplaceLineEndings(", ")))]);
        var edit = Ui.IconButton(Glyph.Edit, "Edit customer", "Quiet", () => { if (RecordForms.Customer(home.Session, x) is { } saved) Pick(saved); });
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 6) };
        DockPanel.SetDock(edit, Dock.Right);
        row.Children.Add(edit);
        var owed = new Insights(App.Db).Account(home.Session, x.Id).Due.Total - (existing?.Balance ?? 0);
        if (owed > 0)
        {
            var tag = Ui.Tag("Part paid", $"Owes {Money.Rupees(owed)} on earlier invoices");
            tag.HorizontalAlignment = HorizontalAlignment.Left;
            row.Children.Add(tag);
        }
        else row.Children.Add(new TextBlock { Text = "Nothing owed on earlier invoices", Style = Ui.Style("Small"), VerticalAlignment = VerticalAlignment.Center });
        customerDetail.Content = Ui.Stack(row, facts);
    }

    private void Pick(Customer chosen)
    {
        customer = chosen;
        customerBox.Text = chosen.Name;
        place.Code = chosen.StateCode;
        Describe();
        Touch();
    }

    private void Choose(Item item)
    {
        picked = item;
        itemPrice.Text = Money.Plain(item.Rate);
        if (Ui.NumberOrNullSafe(itemQuantity.Text) is not > 0) itemQuantity.Text = "1";
        Explain();
        Dispatcher.BeginInvoke(itemQuantity.FocusBox, DispatcherPriority.Input);
    }

    /// <summary>What will be added: the saved item's details, or a note that the typed name is not a saved item.</summary>
    private void Explain()
    {
        var save = (Button)itemNote.Tag;
        var typed = itemBox.Text.Trim();
        picked ??= typed.Length == 0 ? null : catalogue.Search(home.Session, typed, limit: 50).FirstOrDefault(x => string.Equals(x.Name, typed, StringComparison.OrdinalIgnoreCase));
        save.Visibility = Visibility.Collapsed;
        itemNote.Foreground = Ui.Brush("InkSoft");
        if (picked is { } x) itemNote.Text = $"Saved price {Money.Rupees(x.Rate)} for each {x.Unit}, GST {Money.Plain(x.GstRate)}%{(x.HsnSac.Length > 0 ? ", HSN/SAC " + x.HsnSac : "")}. A price changed here applies to this bill only.";
        else if (typed.Length > 0)
        {
            itemNote.Text = "Not one of your saved items. It can be added to this bill alone.";
            itemNote.Foreground = Ui.Brush("WarnInk");
            if (home.Session.Role.Allows(Permission.ManageCatalogue)) save.Visibility = Visibility.Visible;
        }
        else itemNote.Text = "Choose a saved item: its price is filled in, and can be changed for this bill.";
    }

    /// <summary>Puts the item in the search bar on the bill, then clears the bar for the next one. Lines already on the bill stay.</summary>
    private void AddPicked()
    {
        message.Clear();
        var typed = itemBox.Text.Trim();
        try
        {
            if (typed.Length == 0) throw new BillingException("Choose an item first.");
            var quantity = Ui.Number(itemQuantity.Text, "Quantity");
            if (quantity <= 0) throw new BillingException("Quantity: enter a number above zero.");
            var price = Ui.Number(itemPrice.Text, "Price");
            if (price < 0) throw new BillingException("Price: it cannot be below zero.");
            var line = AddLine(focus: true);
            if (picked is { } item) line.Fill(item, quantity, price);
            else line.Fill(typed, quantity, price, lines.Count > 1 ? lines[^2] : null);
        }
        catch (BillingException problem)
        {
            message.Error(problem.Message);
            itemNote.Text = problem.Message;
            itemNote.Foreground = Ui.Brush("ErrorInk");
            return;
        }
        picked = null;
        (itemBox.Text, itemQuantity.Text, itemPrice.Text) = ("", "1", "");
        Explain();
        itemBox.Box.Focus();
    }

    private LineEditor AddLine(bool focus)
    {
        var line = new LineEditor(units, ++made);
        line.Number(lines.Count + 1);
        line.Fit(compact);
        line.Changed += Touch;
        line.Finished += () => itemBox.Box.Focus();
        line.Removed += () =>
        {
            lines.Remove(line);
            rows.Children.Remove(line.Row);
            for (var i = 0; i < lines.Count; i++) lines[i].Number(i + 1);
            Count();
            Touch();
            itemBox.Box.Focus();
        };
        lines.Add(line);
        rows.Children.Add(line.Row);
        Count();
        if (focus)
        {
            Motion.Enter(line.Row, y: -6, milliseconds: 160);
            Touch();
        }
        return line;
    }

    private void Count()
    {
        empty.Visibility = lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        itemCount.Text = lines.Count == 0 ? "" : DashboardPage.Count(lines.Count, "item") + " on this bill";
    }

    private void Touch()
    {
        if (!ready) return;
        changed = true;
        Recalculate();
    }

    private CalculationOptions Options() => new(Gst.SupplyFor(company.StateCode, place.Code), (PricingMode)pricing.Value!, (DiscountType)discountType.Value!, Ui.NumberOrNull(discount.Text, "Discount") ?? 0, round.IsChecked == true);

    private void Recalculate()
    {
        var complete = lines.Select(x => (Editor: x, Line: x.Draft())).Where(x => x.Line is not null).ToList();
        breakdown.Children.Clear();
        result = null;
        try
        {
            result = InvoiceCalculator.Calculate([.. complete.Select(x => x.Line!)], Options());
        }
        catch (BillingException problem)
        {
            (total.Text, balance.Text) = ("", "");
            breakdown.Children.Add(new TextBlock { Text = problem.Message, Style = Ui.Style("Body"), Foreground = Ui.Brush("ErrorInk"), TextWrapping = TextWrapping.Wrap });
            return;
        }
        total.Text = Money.Rupees(result.GrandTotal);
        foreach (var editor in lines) editor.ShowAmount(null);
        for (var i = 0; i < complete.Count; i++) complete[i].Editor.ShowAmount(result.Lines[i]);
        var paid = Ui.NumberOrNullSafe(received.Text) ?? 0;
        if (Issued) paid = existing!.Paid;
        balance.Text = paid > result.GrandTotal ? "The payment is more than the total" : paid > 0 ? paid == result.GrandTotal ? "Fully paid" : $"Balance {Money.Rupees(result.GrandTotal - paid)}" : complete.Count == 0 ? "Add the first item" : $"{DashboardPage.Count(complete.Count, "item")}, not paid yet";

        void Row(string label, decimal amount)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var value = new TextBlock { Text = Money.Show(amount), Style = Ui.Style("Strong") };
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(value);
            row.Children.Add(new TextBlock { Text = label, Style = Ui.Style("Body") });
            breakdown.Children.Add(row);
        }
        if (result.TotalDiscount > 0)
        {
            Row("Subtotal", result.Subtotal);
            Row("Discounts", -result.TotalDiscount);
        }
        Row("Taxable value", result.Taxable);
        if (Options().Supply == SupplyType.InterState) Row("IGST", result.Igst);
        else
        {
            Row("CGST", result.Cgst);
            Row("SGST", result.Sgst);
        }
        if (result.RoundOff != 0) Row("Round off", result.RoundOff);
    }

    /// <summary>The new customer as typed, not saved yet.</summary>
    private Customer Typed() => new(newName.Text, newGstin.Text, newPhone.Text, newEmail.Text, newAddress.Text, newState.Code);

    private InvoiceInput Read(Customer who)
    {
        if (lines.Count == 0) throw new BillingException(itemBox.Text.Trim().Length > 0 ? "Press Add to bill to put the item on the bill." : "Add at least one item to the bill.");
        return new InvoiceInput(who.Id, date.Required, (WorkType)work.Value!, [.. lines.Select((x, i) => x.Read(i + 1))], token, place.Code, due.Value, (PricingMode)pricing.Value!,
            (DiscountType)discountType.Value!, Ui.NumberOrNull(discount.Text, "Discount") ?? 0, round.IsChecked == true, po.Text, existing?.Input.ChallanNumber ?? "", vehicle.Text, notes.Text);
    }

    private Customer Chosen()
    {
        if (Adding)
        {
            if (newName.Text.Trim().Length == 0) throw new BillingException("Enter the new customer's name.");
            return Typed();
        }
        return customer ?? throw new BillingException(customerBox.Text.Trim().Length == 0 ? "Choose a customer." : $"{customerBox.Text.Trim()} is not in your customer list. Choose from the list, or use Add new customer.");
    }

    /// <summary>The invoice as it would be printed now. Nothing is saved.</summary>
    private void Preview()
    {
        message.Clear();
        try
        {
            var who = Chosen();
            var input = Read(who);
            var options = Options();
            var totals = InvoiceCalculator.Calculate([.. input.Lines.Select(x => new LineInput(x.Quantity, x.Rate, x.GstRate, x.DiscountPercent))], options);
            InvoicePaper.Show(new Invoice(existing?.Id ?? 0, existing?.Number, existing?.Status ?? InvoiceStatus.Draft, existing?.Revision ?? 0, input, who, company, options.Supply, totals, existing?.Paid ?? 0, PaymentState.None, null));
        }
        catch (BillingException problem) { message.Error(problem.Message); }
    }

    private async void Save(bool issue, bool print = false)
    {
        Invoice? saved = null;
        string? unpaid = null;
        await Ui.Submit((FrameworkElement)Content, message, () =>
        {
            var who = Chosen();
            var input = Read(who); // checks the lines before a new customer is saved
            var typed = number.Text.Trim();
            if (issue && !Issued && typed.Length == 0) throw new BillingException("Enter the invoice number.");
            var chosen = typed == offered ? null : typed; // the next number in the series is taken while saving
            var paid = Issued ? 0 : Ui.NumberOrNull(received.Text, "Amount received") ?? 0;
            if (paid < 0) throw new BillingException("Amount received: enter a number above zero.");
            if (paid > 0 && !issue) throw new BillingException("A draft cannot hold a payment. Save the invoice, or clear the amount received.");
            if (result is not null && paid > result.GrandTotal) throw new BillingException($"The amount received is more than the total of {Money.Rupees(result.GrandTotal)}.");
            if (Adding)
            {
                // Saved first, so the bill can name them. If the bill then fails, the customer stays chosen and is not saved twice.
                var added = new Customers(App.Db).Save(home.Session, who);
                customerMode.Value = false;
                (newName.Text, newPhone.Text, newEmail.Text, newGstin.Text, newAddress.Text) = ("", "", "", "", "");
                Pick(added);
                input = input with { CustomerId = added.Id };
            }
            var (way, note, day) = ((PaymentMethod)method.Value!, reference.Text, input.Date < App.Db.Today ? input.Date : App.Db.Today);
            return () =>
            {
                saved = existing is null
                    ? issue ? invoices.Issue(home.Session, input, chosen) : invoices.SaveDraft(home.Session, input)
                    : invoices.Update(home.Session, existing.Id, existing.Revision, input, issue, Issued ? null : chosen);
                if (paid == 0) return;
                try { invoices.RecordPayment(home.Session, saved.Id, day, paid, way, note, paymentToken); }
                catch (BillingException problem) { unpaid = problem.Message; } // the invoice itself is safe
            };
        }, () =>
        {
            changed = false;
            home.ShowInvoice(saved!.Id, saved.Number is null ? "Draft saved" : Issued ? $"Changes to {saved.Number} saved" : $"{saved.Number} saved", print && saved.Number is not null);
            if (unpaid is not null) home.Notify($"The payment was not saved. {unpaid}", error: true);
        });
    }
}

/// <summary>The two halves of the invoice section, always in view at the top: making a new bill, and the bills already saved.</summary>
public static class InvoiceSection
{
    public static Border Switch(HomeView home, bool newBill)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var group = "InvoiceSection" + Guid.NewGuid().ToString("N");
        RadioButton here = null!;
        foreach (var (isNew, glyph, name) in new[] { (true, Glyph.Add, "New bill"), (false, Glyph.Invoice, "Saved invoices") })
        {
            var icon = Ui.Icon(glyph, 14);
            icon.Margin = new Thickness(0, 1, 8, 0);
            var button = new RadioButton { Style = Ui.Style("Segment"), GroupName = group, IsChecked = isNew == newBill, Height = 38, FontSize = 14, Padding = new Thickness(16, 0, 16, 0),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } } } };
            AutomationProperties.SetName(button, name);
            if (isNew == newBill) here = button;
            else button.Checked += (_, _) =>
            {
                if (isNew) home.NewInvoice(); else home.Open("Invoices", new InvoicesPage(home));
                here.IsChecked = true; // still right if leaving was refused, such as to keep unsaved work
            };
            row.Children.Add(button);
        }
        return new Border { BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(1), Background = Brushes.White, Child = row, VerticalAlignment = VerticalAlignment.Center };
    }
}
