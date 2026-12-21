using Billing.Core;
using Billing.Data;
using Xunit;

namespace Billing.Tests;

/// <summary>The figures on the home page and the customer page must agree with the invoices behind them. Today is 1 December 2026.</summary>
public sealed class InsightTests : IDisposable
{
    private readonly Workspace w = new();
    private Insights Insights => new(w.Db);
    public void Dispose() => w.Dispose();

    /// <summary>1,000.00 with 18% GST is 1,180.00.</summary>
    private Invoice Issue(int daysAgo, int? dueDaysAgo = null, Customer? customer = null)
    {
        var day = w.Db.Today.AddDays(-daysAgo);
        return w.Invoices.Issue(w.Admin, w.Input(date: day) with { CustomerId = (customer ?? w.Customer).Id, DueDate = dueDaysAgo is { } due ? w.Db.Today.AddDays(-due) : null });
    }

    private void Pay(Invoice invoice, decimal amount, int daysAgo = 0) => w.Invoices.RecordPayment(w.Admin, invoice.Id, w.Db.Today.AddDays(-daysAgo), amount, PaymentMethod.Upi, "", Guid.NewGuid().ToString());

    [Fact]
    public void The_home_page_agrees_with_the_invoices()
    {
        Issue(0);
        var late = Issue(40, dueDaysAgo: 10); // 22 October
        Pay(late, 180);
        Pay(Issue(31), 1180, daysAgo: 20); // 31 October, paid in November
        w.Invoices.Cancel(w.Admin, Issue(0).Id, "test");
        w.Invoices.SaveDraft(w.Admin, w.Input());

        var x = Insights.Dashboard(w.Admin);
        Assert.Equal((1180m, 1L, 180m, 180m, 1000m), (x.Billed, x.Invoices, x.Received, x.Cgst + x.Sgst + x.Igst, x.Taxable));
        Assert.Equal((2180m, 1000m, 1L, 1L), (x.Due.Total, x.Overdue, x.OverdueCount, x.Drafts));
        Assert.Equal([1180m, 1000m, 0m, 0m], x.Due.Amounts);
        Assert.Equal([1L, 1L, 0L, 0L], x.Due.Counts);
        Assert.Equal(late.Number, x.ToCollect[0].Number); // overdue comes first
        Assert.True(x.ToCollect[0].Overdue);
        Assert.Equal((12, new DateOnly(2026, 4, 1)), (x.Months.Count, x.Months[0].Month));
        Assert.Equal((2360m, 0m), (x.Months[6].Billed, x.Months[6].Received));
        Assert.Equal((0m, 1180m), (x.Months[7].Billed, x.Months[7].Received));
        Assert.Equal((1180m, 180m), (x.Months[8].Billed, x.Months[8].Received));
        Assert.Equal(("CNC laser cutting", 3000m), (x.Work.Single().Name, x.Work.Single().Amount));
        Assert.Equal((w.Customer.Id, 3540m, 3L), (x.Customers.Single().Id!.Value, x.Customers.Single().Amount, x.Customers.Single().Count));
    }

    [Fact]
    public void Every_age_opens_exactly_the_invoices_it_counts()
    {
        foreach (var days in new[] { 0, 30, 31, 60, 61, 90, 91, 200 }) Issue(days);
        var due = Insights.Dashboard(w.Admin).Due;
        (int? Least, int? Most)[] ages = [(null, 30), (31, 60), (61, 90), (91, null)];
        for (var i = 0; i < 4; i++)
        {
            var summary = w.Invoices.Summarise(w.Admin, new InvoiceFilter(View: InvoiceView.Due, MinimumAge: ages[i].Least, MaximumAge: ages[i].Most));
            Assert.Equal((due.Counts[i], due.Amounts[i]), (summary.Count, summary.Balance));
            Assert.Equal(2, summary.Count);
        }
    }

    [Fact]
    public void Each_customer_has_their_own_account()
    {
        var other = new Customers(w.Db).Save(w.Admin, new Customer("Another Works"));
        Issue(5);
        Pay(Issue(50, dueDaysAgo: 20, customer: other), 500);
        Issue(300, customer: other); // last financial year
        var accounts = Insights.Accounts(w.Admin).ToDictionary(x => x.Customer.Id);
        Assert.Equal((1L, 1180m, 1180m, 0m), (accounts[w.Customer.Id].Invoices, accounts[w.Customer.Id].Billed, accounts[w.Customer.Id].Balance, accounts[w.Customer.Id].Overdue));
        Assert.Equal((2L, 1180m, 1860m, 680m, w.Db.Today.AddDays(-50)), (accounts[other.Id].Invoices, accounts[other.Id].Billed, accounts[other.Id].Balance, accounts[other.Id].Overdue, accounts[other.Id].LastInvoice!.Value));
        var (due, months) = Insights.Account(w.Admin, other.Id);
        Assert.Equal((1860m, 1180m, 500m), (due.Total, months.Sum(x => x.Billed), months.Sum(x => x.Received)));
    }

    [Fact]
    public void Tab_counts_and_totals_cover_every_page()
    {
        for (var i = 0; i < 12; i++) Issue(i, dueDaysAgo: i > 8 ? 1 : null);
        Pay(Issue(0), 1180);
        w.Invoices.SaveDraft(w.Admin, w.Input());
        w.Invoices.Cancel(w.Admin, Issue(0).Id, "test");
        var filter = new InvoiceFilter(Limit: 5);
        var counts = w.Invoices.Counts(w.Admin, filter);
        foreach (var view in Enum.GetValues<InvoiceView>()) Assert.Equal(w.Invoices.Search(w.Admin, filter with { View = view, Limit = 100 }).Count, counts[view]);
        Assert.Equal((15L, 3L), (counts[InvoiceView.All], counts[InvoiceView.Overdue]));
        Assert.Equal((15L, 13 * 1180m, 12 * 1180m), w.Invoices.Summarise(w.Admin, filter) is var sum ? (sum.Count, sum.Total, sum.Balance) : default);
    }

    [Fact]
    public void The_list_sorts_by_every_column()
    {
        var other = new Customers(w.Db).Save(w.Admin, new Customer("another works"));
        for (var i = 0; i < 101; i++) Issue(i % 7, customer: i % 2 == 0 ? other : null);
        Pay(w.Invoices.Issue(w.Admin, w.Input(rate: 5000)), 5000);
        List<InvoiceRow> Sorted(InvoiceSort sort, bool up = true) => w.Invoices.Search(w.Admin, new InvoiceFilter(Sort: sort, OldestFirst: up, Limit: 200));
        Assert.Equal(["INV-98", "INV-99", "INV-100", "INV-101", "INV-102"], Sorted(InvoiceSort.Number).Skip(97).Select(x => x.Number!));
        Assert.Equal(other.Name, Sorted(InvoiceSort.Customer)[0].CustomerName);
        Assert.Equal("INV-102", Sorted(InvoiceSort.Total, up: false)[0].Number);
        Assert.Equal("INV-102", Sorted(InvoiceSort.Balance)[0].Number); // 5,900 less 5,000 is the smallest balance
        Assert.Equal(Sorted(InvoiceSort.Date).Select(x => x.Date).Order(), Sorted(InvoiceSort.Date).Select(x => x.Date));
        // Pages never repeat or lose an invoice
        var pages = Enumerable.Range(0, 5).SelectMany(i => w.Invoices.Search(w.Admin, new InvoiceFilter(Sort: InvoiceSort.Customer, Limit: 25, Offset: i * 25))).Select(x => x.Id).ToList();
        Assert.Equal((102, 102), (pages.Count, pages.Distinct().Count()));
    }

    [Fact]
    public void An_empty_installation_has_an_empty_home_page()
    {
        var x = Insights.Dashboard(w.Admin);
        Assert.Equal((0m, 0m, 0m, 0), (x.Billed, x.Due.Total, x.Received, x.ToCollect.Count));
        Assert.All(x.Months, month => Assert.Equal(0, month.Billed + month.Received));
    }

    [Fact]
    public void Each_period_is_compared_with_a_fair_earlier_one()
    {
        var today = new DateOnly(2026, 12, 1); // a Tuesday
        Span Of(PeriodKind kind) => Span.For(kind, today);
        Assert.Equal((today, today, today.AddDays(-1), today.AddDays(-1)), Of(PeriodKind.Today) is var a ? (a.From, a.To, a.PreviousFrom, a.PreviousTo) : default);
        Assert.Equal((new DateOnly(2026, 11, 30), new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 24)), Of(PeriodKind.Week) is var b ? (b.From, b.PreviousFrom, b.PreviousTo) : default);
        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 1)), Of(PeriodKind.Month) is var c ? (c.From, c.PreviousFrom, c.PreviousTo) : default);
        Assert.Equal((30, new DateOnly(2026, 10, 3), new DateOnly(2026, 11, 1)), Of(PeriodKind.Days30) is var d ? (d.Days, d.PreviousFrom, d.PreviousTo) : default);
        Assert.Equal((new DateOnly(2026, 4, 1), new DateOnly(2025, 4, 1), new DateOnly(2025, 12, 1)), Of(PeriodKind.Year) is var e ? (e.From, e.PreviousFrom, e.PreviousTo) : default);
        Assert.Equal(new DateOnly(2026, 2, 28), Span.For(PeriodKind.Month, new DateOnly(2026, 3, 31)).PreviousTo); // a shorter month ends early
        Assert.Equal((10, new DateOnly(2026, 1, 1)), Span.For(PeriodKind.Custom, today, new DateOnly(2026, 1, 11), new DateOnly(2026, 1, 20)) is var f ? (f.Days, f.PreviousFrom) : default);
        Assert.Throws<BillingException>(() => Span.For(PeriodKind.Custom, today, today, today.AddDays(-1)));
        Assert.Equal(today.AddDays(-6), Of(PeriodKind.Today).ChartFrom);
    }

    [Fact]
    public void A_period_counts_its_own_invoices_and_payments()
    {
        var month = Span.For(PeriodKind.Days30, w.Db.Today);
        Assert.Null(Insights.Period(w.Admin, month).Before); // no records yet, so nothing to compare
        Issue(50); // only the period before
        var paid = Issue(1);
        Pay(paid, 1180);
        Pay(Issue(2, dueDaysAgo: 1), 180);
        Issue(3);
        w.Invoices.Cancel(w.Admin, Issue(4).Id, "test");
        w.Invoices.SaveDraft(w.Admin, w.Input());

        var x = Insights.Period(w.Admin, month);
        Assert.Equal((3540m, 3000m, 540m, 3L, 1360m), (x.Now.Billed, x.Now.Taxable, x.Now.Gst, x.Now.Issued, x.Now.Received));
        Assert.Null(x.Before); // the first invoice is after the start of the earlier period
        Assert.Equal((1L, 2L, 2180m, 1L, 1000m, 1360m), (x.Paid, x.Pending, x.PendingAmount, x.Overdue, x.OverdueAmount, x.Settled));
        Assert.Equal((30, 3540m, 3L), (x.Days.Count, x.Days.Sum(d => d.Billed), x.Days.Sum(d => d.Issued)));

        Issue(70); // now the records reach back far enough
        var compared = Insights.Period(w.Admin, month);
        Assert.Equal((1180m, 1L), (compared.Before!.Billed, compared.Before.Issued));
        Assert.Equal(("CNC laser cutting", 3000m), (compared.Work.Single().Name, compared.Work.Single().Amount));
    }

    [Fact]
    public void The_chart_groups_days_by_the_length_of_the_period()
    {
        Issue(0);
        Issue(100);
        var today = Insights.Period(w.Admin, Span.For(PeriodKind.Today, w.Db.Today)).Trend();
        Assert.Equal((7, 1, 1180m), (today.Count, today.Count(x => x.InPeriod), today[^1].Billed));
        var quarter = Insights.Period(w.Admin, Span.For(PeriodKind.Days90, w.Db.Today)).Trend();
        Assert.Equal((13, 7), (quarter.Count, quarter[0].To.DayNumber - quarter[0].From.DayNumber + 1));
        var year = Insights.Period(w.Admin, Span.For(PeriodKind.Year, w.Db.Today)).Trend();
        Assert.Equal((9, new DateOnly(2026, 4, 1), 2360m), (year.Count, year[0].From, year.Sum(x => x.Billed)));
    }

    [Fact]
    public void Alerts_name_what_needs_attention()
    {
        Assert.Equal(0, Insights.Attention(w.Admin).Count);
        Issue(20, dueDaysAgo: 5);
        Issue(2, dueDaysAgo: -3);
        Issue(2, dueDaysAgo: -30);
        Pay(Issue(2, dueDaysAgo: 2), 1180);
        w.Invoices.SaveDraft(w.Admin, w.Input());
        var x = Insights.Attention(w.Admin);
        Assert.Equal((1L, 1180m, 1L, 1180m, 1L, 3), (x.Overdue, x.OverdueAmount, x.DueSoon, x.DueSoonAmount, x.Drafts, x.Count));
    }
}
