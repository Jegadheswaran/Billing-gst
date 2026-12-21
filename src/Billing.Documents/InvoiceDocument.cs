using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Billing.Core;
using Billing.Data;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Billing.Documents;

/// <summary>An A4 invoice. One layout is used for the preview, the printer and the PDF, so they cannot differ.</summary>
public sealed class InvoiceDocument
{
    private const double Wide = 595.28, High = 841.89, Left = 34, Right = Wide - 34, Full = Right - Left, Bottom = High - 44;
    private static readonly XColor Navy = XColor.FromArgb(1, 20, 70), Royal = XColor.FromArgb(0, 70, 200), Ink = XColor.FromArgb(16, 24, 48), Soft = XColor.FromArgb(82, 96, 127),
        Rule = XColor.FromArgb(190, 198, 212), Tint = XColor.FromArgb(240, 243, 249);

    private readonly Face name = new(17, true), title = new(14, true), strong = new(9.5, true), small = new(8.2), smallStrong = new(8.2, true), tiny = new(7.4), total = new(11.5, true);
    private readonly Invoice invoice;
    private readonly string copy;
    private readonly List<Page> pages = [];
    private readonly XGraphics measure = XGraphics.CreateMeasureContext(new XSize(Wide, High), XGraphicsUnit.Point, XPageDirection.Downwards);
    private readonly XImage logo;
    private Page page;
    private double y;

    public InvoiceDocument(Invoice invoice, string copy = "Original for recipient")
    {
        (this.invoice, this.copy) = (invoice, copy);
        var bytes = new MemoryStream();
        using (var picture = typeof(InvoiceDocument).Assembly.GetManifestResourceStream("logo.png")!) picture.CopyTo(bytes);
        bytes.Position = 0;
        logo = XImage.FromStream(bytes);

        page = NewPage();
        Header();
        Parties();
        Lines();
        Closing();
        if (pages.Count > 1)
            for (var i = 0; i < pages.Count; i++)
                pages[i].Text($"Page {i + 1} of {pages.Count}", tiny, Soft, Left, High - 30, Full, Align.Right);
        if (invoice.Status == InvoiceStatus.Cancelled) Stamp("CANCELLED");
        if (invoice.Status == InvoiceStatus.Draft) Stamp("DRAFT");
    }

    public int PageCount => pages.Count;
    private bool InterState => invoice.Supply == SupplyType.InterState;

    private Page NewPage()
    {
        var added = new Page(measure);
        pages.Add(added);
        return added;
    }

    private static string Show(DateOnly date) => date.ToString("dd-MM-yyyy");

    private void Header()
    {
        var company = invoice.Company;
        const double top = 28, height = 94, block = 104, middle = top + height / 2;
        page.Fill(Royal, new(Left + block, top), new(Left + block + 7, top), new(Left + block + 18, middle), new(Left + block + 7, top + height), new(Left + block, top + height), new(Left + block + 11, middle));
        page.Fill(Navy, new(Left, top), new(Left + block, top), new(Left + block + 11, middle), new(Left + block, top + height), new(Left, top + height));
        const double picture = height - 6;
        page.Add(g => g.DrawImage(logo, Left + 5, top + 3, picture * 464 / 436, picture));

        const double x = Left + block + 30, side = 150, width = Right - side - 14 - x;
        var left = page.Text(company.Name, name, Navy, x, top - 4, width);
        if (company.Tagline.Length > 0) left = page.Text(company.Tagline, small, Royal, x, left, width) + 2;
        left = page.Text(company.Address, small, Ink, x, left, width);
        if (company.Phone.Length > 0) left = page.Text("Phone " + company.Phone, small, Ink, x, left, width);
        if (company.Email.Length > 0) left = page.Text(company.Email, small, Ink, x, left, width);
        if (company.Gstin.Length > 0) left = page.Text($"GSTIN {company.Gstin}", strong, Ink, x, left + 2, width);

        var right = page.Text(company.Gstin.Length > 0 ? "TAX INVOICE" : "INVOICE", title, Navy, Right - side, top - 2, side, Align.Right);
        right = page.Text(invoice.Status == InvoiceStatus.Draft ? "Draft, not a valid invoice" : copy, tiny, Soft, Right - side, right, side, Align.Right) + 8;
        right = Pair("Invoice no.", invoice.Number ?? "Not given yet", Right - side, right, side);
        right = Pair("Date", Show(invoice.Input.Date), Right - side, right, side);
        if (invoice.Input.DueDate is { } due) right = Pair("Due date", Show(due), Right - side, right, side);
        y = Math.Max(Math.Max(left, right), top + height) + 10;
    }

    private double Pair(string label, string value, double x, double top, double width)
    {
        page.Text(label, small, Soft, x, top + 1, 58);
        return page.Text(value, strong, Ink, x + 58, top, width - 58, Align.Right) + 1;
    }

    private void Parties()
    {
        page.Line(Rule, 0.7, Left, y, Right, y);
        y += 8;
        var (customer, input, half) = (invoice.Customer, invoice.Input, Full / 2 - 12);
        var left = page.Text("Bill to", small, Soft, Left, y, half);
        left = page.Text(customer.Name, strong, Ink, Left, left, half);
        if (customer.Address.Length > 0) left = page.Text(customer.Address, small, Ink, Left, left, half);
        left = page.Text($"State: {Gst.States[customer.StateCode]} ({customer.StateCode})", small, Ink, Left, left, half);
        if (customer.Phone.Length > 0) left = page.Text("Phone " + customer.Phone, small, Ink, Left, left, half);
        if (customer.Gstin.Length > 0) left = page.Text("GSTIN " + customer.Gstin, smallStrong, Ink, Left, left, half);

        var (x, right) = (Left + Full / 2 + 12, y);
        (string Label, string Value)[] details =
        [
            ("Work", input.WorkType == WorkType.JobWork ? "Job work" : "Supply"), ("Place of supply", $"{Gst.States[input.PlaceOfSupply!]} ({input.PlaceOfSupply})"),
            ("PO number", input.PoNumber), ("Challan number", input.ChallanNumber), ("Vehicle number", input.VehicleNumber), ("Reverse charge", "No"),
        ];
        foreach (var (label, value) in details.Where(detail => detail.Value.Length > 0))
        {
            page.Text(label, small, Soft, x, right, 84);
            right = page.Text(value, small, Ink, x + 84, right, half - 84) + 1;
        }
        y = Math.Max(left, right) + 10;
    }

    private sealed record Column(string Heading, double Width, Align Align, Func<int, string> Value);

    private Column[] Columns()
    {
        var (lines, amounts) = (invoice.Input.Lines, invoice.Totals.Lines);
        List<Column> columns =
        [
            new("#", 22, Align.Left, i => $"{i + 1}"),
            new("Description", 0, Align.Left, i => lines[i].Description),
            new("HSN/SAC", 50, Align.Left, i => lines[i].HsnSac),
            new("Qty", 46, Align.Right, i => Money.Plain(lines[i].Quantity)),
            new("Unit", 44, Align.Left, i => lines[i].Unit),
            new("Rate", 56, Align.Right, i => Money.Show(lines[i].Rate)),
            new("Disc %", 38, Align.Right, i => lines[i].DiscountPercent == 0 ? "" : Money.Plain(lines[i].DiscountPercent)),
            new("Taxable", 64, Align.Right, i => Money.Show(amounts[i].Taxable)),
            new("GST %", 38, Align.Right, i => Money.Plain(lines[i].GstRate)),
            new("Amount", 68, Align.Right, i => Money.Show(amounts[i].Total)),
        ];
        if (lines.All(x => x.DiscountPercent == 0)) columns.RemoveAt(6);
        columns[1] = columns[1] with { Width = Full - columns.Sum(x => x.Width) };
        return [.. columns];
    }

    private void Lines()
    {
        var columns = Columns();
        const double gap = 4;
        void Heading()
        {
            page.Box(Navy, Left, y, Full, 18);
            var x = Left;
            foreach (var column in columns)
            {
                page.Text(column.Heading, smallStrong, XColors.White, x + gap, y + 3, column.Width - 2 * gap + 1, column.Align);
                x += column.Width;
            }
            y += 22;
        }
        Heading();
        for (var i = 0; i < invoice.Input.Lines.Count; i++)
        {
            var line = invoice.Input.Lines[i];
            var detail = Detail(line);
            var width = columns[1].Width - 2 * gap;
            var height = small.Wrap(measure, line.Description, width).Count * small.LineHeight + (detail.Length == 0 ? 0 : tiny.Wrap(measure, detail, width).Count * tiny.LineHeight) + 7;
            if (y + height > Bottom)
            {
                Continue();
                Heading();
            }
            var (x, below) = (Left, y);
            foreach (var column in columns)
            {
                var end = page.Text(column.Value(i), small, Ink, x + gap, y, column.Width - 2 * gap, column.Align);
                if (column.Heading == "Description" && detail.Length > 0) end = page.Text(detail, tiny, Soft, x + gap, end, width);
                below = Math.Max(below, end);
                x += column.Width;
            }
            y = below + 3;
            page.Line(Rule, 0.4, Left, y, Right, y);
            y += 4;
        }
    }

    private static string Detail(InvoiceLine line)
    {
        static string Size(decimal? value) => Money.Plain(value!.Value);
        var size = line switch
        {
            { Length: > 0, Width: > 0, Thickness: > 0 } => $"{Size(line.Length)} × {Size(line.Width)} × {Size(line.Thickness)} mm",
            { Length: > 0, Width: > 0 } => $"{Size(line.Length)} × {Size(line.Width)} mm",
            { Thickness: > 0 } => $"{Size(line.Thickness)} mm thick",
            _ => "",
        };
        var made = string.Join(", ", new[] { line.PartNumber.Length > 0 ? "Part " + line.PartNumber : "", line.Material, size }.Where(x => x.Length > 0));
        return string.Join(". ", new[] { line.Details.Trim(), made }.Where(x => x.Length > 0));
    }

    private void Continue()
    {
        page.Text("Continued on the next page", tiny, Soft, Left, High - 30, Full);
        page = NewPage();
        page.Text(invoice.Company.Name, strong, Navy, Left, 28, Full);
        page.Text($"Invoice {invoice.Number ?? "draft"}, {Show(invoice.Input.Date)}", small, Ink, Left, 28, Full, Align.Right);
        y = 48;
    }

    /// <summary>Totals, tax, bank details and signature stay together on one page.</summary>
    private void Closing()
    {
        // Laid out once on a scratch page to learn the height.
        var (real, start) = (page, y);
        page = new Page(measure);
        ClosingBlock();
        var height = y - start;
        (page, y) = (real, start);
        if (y + height > Bottom) Continue();
        ClosingBlock();
        foreach (var (heading, text) in new[] { (Heading: "Notes", Text: invoice.Input.Notes), (Heading: "Terms", Text: invoice.Company.Terms) }.Where(x => x.Text.Length > 0))
        {
            var needed = tiny.Wrap(measure, text, Full).Count * tiny.LineHeight + small.LineHeight + 6;
            if (y + needed > Bottom) Continue();
            y = page.Text(heading, smallStrong, Ink, Left, y + 6, Full);
            y = page.Text(text, tiny, Ink, Left, y, Full);
        }
    }

    private void ClosingBlock()
    {
        var totals = invoice.Totals;
        y += 6;
        const double side = 206, gap = 22, width = Full - side - gap, x = Right - side;
        var right = y;
        void Row(string label, decimal amount, bool always = false)
        {
            if (amount == 0 && !always) return;
            page.Text(label, small, Ink, x, right, side - 80);
            right = page.Text(Money.Show(amount), small, Ink, x + side - 84, right, 80, Align.Right) + 1.5;
        }
        if (totals.TotalDiscount > 0)
        {
            Row(invoice.Input.Pricing == PricingMode.GstIncluded ? "Subtotal, with GST" : "Subtotal", totals.Subtotal);
            Row("Line discounts", -totals.LineDiscounts);
            Row("Discount", -totals.InvoiceDiscount);
        }
        Row("Taxable value", totals.Taxable, always: true);
        Row("CGST", totals.Cgst, !InterState);
        Row("SGST", totals.Sgst, !InterState);
        Row("IGST", totals.Igst, InterState);
        Row("Round off", totals.RoundOff);
        right += 3;
        page.Box(Navy, x, right, side, 23);
        page.Text("Total", total, XColors.White, x + 7, right + 3.5, 60);
        page.Text(Money.Rupees(totals.GrandTotal), total, XColors.White, x + 60, right + 3.5, side - 67, Align.Right);
        right += 29;
        if (invoice.Paid > 0)
        {
            Row("Received", invoice.Paid);
            Row("Balance due", invoice.Balance, always: true);
        }

        var left = page.Text("Amount in words", small, Soft, Left, y, width);
        left = page.Text(AmountInWords.Rupees(totals.GrandTotal), smallStrong, Ink, Left, left, width) + 7;
        left = TaxTable(left, width) + 7;
        if (invoice.Input.Pricing == PricingMode.GstIncluded) left = page.Text("The rates shown include GST.", tiny, Soft, Left, left, width) + 4;
        var company = invoice.Company;
        if (company.BankAccount.Length > 0)
        {
            left = page.Text("Bank details", small, Soft, Left, left, width);
            string[] bank = [company.BankName, "Account " + company.BankAccount, company.BankIfsc.Length > 0 ? "IFSC " + company.BankIfsc : ""];
            left = page.Text(string.Join("\n", bank.Where(line => line.Length > 0)), small, Ink, Left, left, width);
        }

        right = Math.Max(right + 8, left - 54);
        right = page.Text("For " + company.Name, smallStrong, Ink, x, right, side, Align.Right) + 32;
        right = page.Text("Authorised signatory", small, Soft, x, right, side, Align.Right);
        y = Math.Max(left, right) + 6;
        page.Line(Rule, 0.7, Left, y, Right, y);
    }

    private double TaxTable(double top, double width)
    {
        string[] headings = InterState ? ["GST %", "Taxable", "IGST", "Total GST"] : ["GST %", "Taxable", "CGST", "SGST", "Total GST"];
        var cell = width / headings.Length;
        page.Box(Tint, Left, top, width, 14);
        for (var i = 0; i < headings.Length; i++) page.Text(headings[i], tiny, Ink, Left + i * cell + 3, top + 2, cell - 6, i == 0 ? Align.Left : Align.Right);
        top += 16;
        foreach (var row in invoice.Totals.TaxSummary)
        {
            decimal[] values = InterState ? [row.Taxable, row.Igst, row.Tax] : [row.Taxable, row.Cgst, row.Sgst, row.Tax];
            page.Text(Money.Plain(row.Rate), tiny, Ink, Left + 3, top, cell - 6);
            for (var i = 0; i < values.Length; i++) page.Text(Money.Show(values[i]), tiny, Ink, Left + (i + 1) * cell + 3, top, cell - 6, Align.Right);
            top += tiny.LineHeight + 1;
        }
        return top;
    }

    private void Stamp(string word)
    {
        var face = new Face(64, true);
        foreach (var sheet in pages)
            sheet.Add(g =>
            {
                var state = g.Save();
                g.TranslateTransform(Wide / 2, High / 2);
                g.RotateTransform(-32);
                face.Draw(g, word, XColor.FromArgb(44, 166, 27, 27), -face.Measure(g, word) / 2, -44);
                g.Restore(state);
            });
    }

    public void SavePdf(Stream target)
    {
        using var pdf = new PdfDocument();
        pdf.Info.Title = $"Invoice {invoice.Number ?? "draft"}";
        pdf.Info.Author = invoice.Company.Name;
        foreach (var sheet in pages)
        {
            var added = pdf.AddPage();
            (added.Width, added.Height) = (XUnit.FromPoint(Wide), XUnit.FromPoint(High));
            using var g = XGraphics.FromPdfPage(added);
            sheet.Draw(g);
        }
        pdf.Save(target, closeStream: false);
    }

    /// <summary>One page for the screen or the printer, at 96 units to the inch.</summary>
    public DrawingVisual Visual(int index)
    {
        var visual = new DrawingVisual();
        using var context = visual.RenderOpen();
        context.DrawRectangle(Brushes.White, null, new Rect(Size));
        using var g = XGraphics.FromDrawingContext(context, new XSize(Wide, High), XGraphicsUnit.Point);
        pages[index].Draw(g);
        return visual;
    }

    public static Size Size => new(Wide * 96 / 72, High * 96 / 72);

    /// <summary>All pages of one or more copies, in order, for the printer.</summary>
    public static DocumentPaginator Print(IReadOnlyList<InvoiceDocument> copies) => new Paginator(copies);

    private sealed class Paginator(IReadOnlyList<InvoiceDocument> copies) : DocumentPaginator
    {
        private readonly (InvoiceDocument Copy, int Index)[] sheets = [.. copies.SelectMany(x => Enumerable.Range(0, x.PageCount).Select(i => (x, i)))];
        public override DocumentPage GetPage(int number) => new(sheets[number].Copy.Visual(sheets[number].Index), Size, new Rect(Size), new Rect(Size));
        public override bool IsPageCountValid => true;
        public override int PageCount => sheets.Length;
        public override Size PageSize { get => Size; set { } }
        public override IDocumentPaginatorSource? Source => null;
    }
}
