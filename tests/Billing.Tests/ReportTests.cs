using System.Globalization;
using Billing.Core;
using Billing.Data;

namespace Billing.Tests;

public sealed class ReportTests : IDisposable
{
    private readonly Workspace w = new();
    private readonly Reports reports;
    private readonly DateOnly from = new(2026, 4, 1), to = new(2027, 3, 31);
    public ReportTests() => reports = new Reports(w.Db);
    public void Dispose() => w.Dispose();

    private decimal Total(ReportKind kind, string column)
    {
        var table = reports.Run(w.Admin, kind, from, to);
        return Convert.ToDecimal(table.Totals[table.Columns.ToList().FindIndex(x => x.Name == column)]);
    }

    [Fact]
    public void Every_report_agrees_with_the_invoices_to_the_paisa()
    {
        var random = new Random(7);
        var other = new Customers(w.Db).Save(w.Admin, new Customer("Kerala Fabricators", StateCode: "32"));
        var made = new List<Invoice>();
        for (var i = 0; i < 60; i++)
            made.Add(w.Invoices.Issue(w.Admin, w.Input(date: w.Db.Today.AddDays(-random.Next(200))) with
            {
                CustomerId = i % 3 == 0 ? other.Id : w.Customer.Id,
                Lines = [.. Enumerable.Range(0, random.Next(1, 5)).Select(_ => new InvoiceLine("Work", "kg", random.Next(1, 90000) / 1000m, random.Next(1, 90000) / 100m, new[] { 0m, 5, 12, 18 }[random.Next(4)], HsnSac: "7326"))],
                DiscountValue = random.Next(0, 10), RoundToRupee = i % 2 == 0,
            }));
        var first = w.Invoices.Issue(w.Admin, w.Input(rate: 500));
        made.Add(first);
        w.Invoices.SaveDraft(w.Admin, w.Input(rate: 99999));
        w.Invoices.Cancel(w.Admin, w.Invoices.Issue(w.Admin, w.Input(rate: 88888)).Id, "Test");
        w.Invoices.RecordPayment(w.Admin, first.Id, w.Db.Today, 10, PaymentMethod.Upi, "", "p1");

        var total = made.Sum(x => x.Totals.GrandTotal);
        Assert.Equal(total, Total(ReportKind.SalesRegister, "Total"));
        Assert.Equal(total, Total(ReportKind.MonthlySales, "Total"));
        Assert.Equal(61, Total(ReportKind.MonthlySales, "Invoices"));
        foreach (var kind in new[] { ReportKind.SalesRegister, ReportKind.GstByRate })
        {
            Assert.Equal(made.Sum(x => x.Totals.Taxable), Total(kind, "Taxable"));
            Assert.Equal(made.Sum(x => x.Totals.Cgst), Total(kind, "CGST"));
            Assert.Equal(made.Sum(x => x.Totals.Sgst), Total(kind, "SGST"));
            Assert.Equal(made.Sum(x => x.Totals.Igst), Total(kind, "IGST"));
        }
        Assert.Equal(made.Sum(x => x.Totals.Tax), Total(ReportKind.HsnSummary, "GST"));
        Assert.Equal(total - 10, Total(ReportKind.CustomerBalances, "Balance"));
        Assert.Equal(10, Total(ReportKind.PaymentsReceived, "Amount"));

        var home = new Insights(w.Db).Dashboard(w.Admin);
        Assert.Equal((total - 10, 1L, 10m), (home.Due.Total, home.Drafts, home.Received));
    }

    [Fact]
    public void The_list_can_be_narrowed_by_payment()
    {
        var overdue = w.Invoices.Issue(w.Admin, w.Input(date: w.Db.Today.AddDays(-9)) with { DueDate = w.Db.Today.AddDays(-2) });
        var paid = w.Invoices.Issue(w.Admin, w.Input());
        w.Invoices.RecordPayment(w.Admin, paid.Id, w.Db.Today, paid.Totals.GrandTotal, PaymentMethod.Cash, "", "p");
        w.Invoices.SaveDraft(w.Admin, w.Input());
        long[] Ids(InvoiceView view) => [.. w.Invoices.Search(w.Admin, new InvoiceFilter(View: view)).Select(x => x.Id)];
        Assert.Equal([overdue.Id], Ids(InvoiceView.Due));
        Assert.Equal([overdue.Id], Ids(InvoiceView.Overdue));
        Assert.Equal([paid.Id], Ids(InvoiceView.Paid));
        Assert.Single(Ids(InvoiceView.Draft));
        Assert.Empty(Ids(InvoiceView.Cancelled));
        Assert.Equal(3, Ids(InvoiceView.All).Length);
    }

    [Fact]
    public void A_new_installation_numbers_invoices_INV_01_onwards()
    {
        Assert.Equal(["INV-01", "INV-02"], new[] { w.Invoices.Issue(w.Admin, w.Input()), w.Invoices.Issue(w.Admin, w.Input()) }.Select(x => x.Number!));
        new CompanyStore(w.Db).SetNumbering(w.Admin, new NumberFormat("INV", false, 2), 100);
        Assert.Equal("INV-100", w.Invoices.Issue(w.Admin, w.Input()).Number);
        Assert.Equal("INV-101", w.Invoices.Issue(w.Admin, w.Input(date: w.Db.Today.AddYears(1))).Number); // never starts again
    }

    [Fact]
    public void Exported_text_cannot_become_a_spreadsheet_formula()
    {
        var customer = new Customers(w.Db).Save(w.Admin, new Customer("=HYPERLINK(\"x\"), Ltd"));
        w.Invoices.Issue(w.Admin, w.Input() with { CustomerId = customer.Id });
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\"), Ltd\"", reports.Run(w.Admin, ReportKind.SalesRegister, from, to).ToCsv());
    }

    [Theory]
    [InlineData("105000.5", "₹1,05,000.50")]
    [InlineData("12345678.9", "₹1,23,45,678.90")]
    [InlineData("-1000", "-₹1,000.00")]
    public void Money_is_shown_the_Indian_way(string amount, string shown) => Assert.Equal(shown, Money.Rupees(decimal.Parse(amount, CultureInfo.InvariantCulture)));

    [Fact]
    public void Quantity_comes_from_the_size()
    {
        Assert.Equal(73.594m, SheetMetal.QuantityFor("kg", "mild steel", 3, 2500, 1250, 1));
        Assert.Equal(10.764m, SheetMetal.QuantityFor("sq ft", "", null, 1000, 1000, 1));
        Assert.Throws<BillingException>(() => SheetMetal.QuantityFor("kg", "unknown", 3, 10, 10, 1));
        Assert.Throws<BillingException>(() => SheetMetal.QuantityFor("hour", "", 3, 10, 10, 1));
    }
}
