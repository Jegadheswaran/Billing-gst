using Billing.Core;
using Microsoft.Data.Sqlite;

namespace Billing.Data;

public sealed record MonthFigures(DateOnly Month, decimal Billed, decimal Received);

/// <param name="Days">Days since the invoice date, so that invoices without a due date are counted too.</param>
public sealed record DueInvoice(long Id, string Number, string Customer, string Phone, decimal Balance, int Days, bool Overdue);

/// <summary>Money owed, by days since billing: up to 30, 31 to 60, 61 to 90, and more.</summary>
public sealed record Ageing(IReadOnlyList<decimal> Amounts, IReadOnlyList<long> Counts)
{
    public static readonly IReadOnlyList<string> Names = ["Up to 30 days", "31 to 60 days", "61 to 90 days", "Over 90 days"];
    public decimal Total => Amounts.Sum();
}

public sealed record Share(string Name, decimal Amount, long Count, long? Id = null);

/// <summary>Everything the home page shows. Cancelled invoices and drafts never count.</summary>
/// <param name="LastMonthToDate">Billed up to the same day of last month, for a fair comparison.</param>
public sealed record Dashboard(
    IReadOnlyList<MonthFigures> Months, decimal Billed, long Invoices, decimal LastMonthToDate, decimal Received, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst,
    Ageing Due, decimal Overdue, long OverdueCount, long Drafts, IReadOnlyList<DueInvoice> ToCollect, IReadOnlyList<Share> Work, IReadOnlyList<Share> Customers);

/// <param name="Billed">In the current financial year.</param>
public sealed record CustomerAccount(Customer Customer, long Invoices, decimal Billed, decimal Balance, decimal Overdue, DateOnly? LastInvoice);

/// <summary>Totals over every invoice that matches, not only the page shown.</summary>
public sealed record InvoiceSummary(long Count, decimal Total, decimal Balance);

/// <summary>Figures for the screens, always worked out from the records.</summary>
public sealed class Insights(Database db)
{
    private const string DueSql = $"""
        (SELECT i.id, i.number, i.customer_id, i.customer_name, i.customer_phone, i.invoice_date, i.due_date, i.grand_total - {Billing.Data.Invoices.PaidSql} AS balance,
           CAST(julianday($today) - julianday(i.invoice_date) AS INTEGER) AS days
         FROM invoices i WHERE i.status = 'Issued')
        """;

    public Dashboard Dashboard(Session session)
    {
        session.Require(Permission.ViewReports);
        using var connection = db.Open();
        var today = db.Today;
        var year = FinancialYear.Of(today);
        var month = new DateOnly(today.Year, today.Month, 1);
        decimal Money(string sql, params (string, object?)[] values) => (connection.Scalar<long?>(sql, values) ?? 0) / 100m;
        const string billed = "SELECT sum(grand_total) FROM invoices WHERE status = 'Issued' AND invoice_date BETWEEN $from AND $to";

        var current = connection.Query("""
            SELECT count(*) AS n, coalesce(sum(grand_total), 0) AS total, coalesce(sum(taxable), 0) AS taxable, coalesce(sum(cgst), 0) AS cgst, coalesce(sum(sgst), 0) AS sgst, coalesce(sum(igst), 0) AS igst
            FROM invoices WHERE status = 'Issued' AND invoice_date BETWEEN $from AND $to
            """, x => (Count: x.Number("n"), Total: x.Hundredths("total"), Taxable: x.Hundredths("taxable"), Cgst: x.Hundredths("cgst"), Sgst: x.Hundredths("sgst"), Igst: x.Hundredths("igst")),
            ("$from", month), ("$to", month.AddMonths(1).AddDays(-1))).Single();
        var months = Months(connection, year.Start, null);
        var overdue = connection.Query($"SELECT count(*) AS n, coalesce(sum(balance), 0) AS total FROM {DueSql} WHERE balance > 0 AND due_date < $today",
            x => (Count: x.Number("n"), Total: x.Hundredths("total")), ("$today", today)).Single();

        return new Dashboard(months, current.Total, current.Count, Money(billed, ("$from", month.AddMonths(-1)), ("$to", today.AddMonths(-1))),
            Money("SELECT sum(amount) FROM payments WHERE voided_at IS NULL AND paid_on BETWEEN $from AND $to", ("$from", month), ("$to", today)),
            current.Taxable, current.Cgst, current.Sgst, current.Igst, Ageing(connection, null), overdue.Total, overdue.Count,
            connection.Scalar<long>("SELECT count(*) FROM invoices WHERE status = 'Draft'"),
            connection.Query($"""
                SELECT *, due_date < $today AS late FROM {DueSql} WHERE balance > 0 ORDER BY coalesce(due_date < $today, 0) DESC, invoice_date, id LIMIT 6
                """, x => new DueInvoice(x.Number("id"), x.Text("number"), x.Text("customer_name"), x.Text("customer_phone"), x.Hundredths("balance"), (int)x.Number("days"), x.NumberOrNull("late") == 1),
                ("$today", today)),
            connection.Query("""
                SELECT coalesce(t.name, CASE WHEN instr(l.description, char(10)) > 0 THEN substr(l.description, 1, instr(l.description, char(10)) - 1) ELSE l.description END) AS name, sum(l.taxable) AS amount, count(DISTINCT i.id) AS n FROM invoice_lines l
                JOIN invoices i ON i.id = l.invoice_id LEFT JOIN items t ON t.id = l.item_id
                WHERE i.status = 'Issued' AND i.invoice_date BETWEEN $from AND $to GROUP BY coalesce(t.name, CASE WHEN instr(l.description, char(10)) > 0 THEN substr(l.description, 1, instr(l.description, char(10)) - 1) ELSE l.description END) COLLATE NOCASE ORDER BY amount DESC LIMIT 5
                """, x => new Share(x.Text("name"), x.Hundredths("amount"), x.Number("n")), ("$from", year.Start), ("$to", year.End)),
            connection.Query("""
                SELECT c.id, c.name, sum(i.grand_total) AS amount, count(*) AS n FROM invoices i JOIN customers c ON c.id = i.customer_id
                WHERE i.status = 'Issued' AND i.invoice_date BETWEEN $from AND $to GROUP BY c.id ORDER BY amount DESC, c.name LIMIT 5
                """, x => new Share(x.Text("name"), x.Hundredths("amount"), x.Number("n"), x.Number("id")), ("$from", year.Start), ("$to", year.End)));
    }

    /// <summary>The figures of one period, worked out in a few queries.</summary>
    public PeriodFigures Period(Session session, Span span)
    {
        session.Require(Permission.ViewReports);
        using var connection = db.Open();
        var today = db.Today;
        PeriodTotals Totals(DateOnly from, DateOnly to)
        {
            (string, object?)[] values = [("$from", from), ("$to", to)];
            var sums = connection.Query("""
                SELECT count(*) AS n, coalesce(sum(grand_total), 0) AS total, coalesce(sum(taxable), 0) AS taxable, coalesce(sum(cgst + sgst + igst), 0) AS gst
                FROM invoices WHERE status = 'Issued' AND invoice_date BETWEEN $from AND $to
                """, x => (Count: x.Number("n"), Total: x.Hundredths("total"), Taxable: x.Hundredths("taxable"), Gst: x.Hundredths("gst")), values).Single();
            var received = (connection.Scalar<long?>("SELECT sum(amount) FROM payments WHERE voided_at IS NULL AND paid_on BETWEEN $from AND $to", values) ?? 0) / 100m;
            return new PeriodTotals(sums.Total, sums.Taxable, sums.Gst, sums.Count, received);
        }

        var first = connection.Scalar<string?>("SELECT min(invoice_date) FROM invoices WHERE status = 'Issued'");
        var comparable = first is not null && DateOnly.ParseExact(first, "yyyy-MM-dd") <= span.PreviousFrom;
        var state = connection.Query($"""
            SELECT coalesce(sum(paid >= total), 0) AS paid, coalesce(sum(paid < total), 0) AS pending, coalesce(sum(CASE WHEN paid < total THEN total - paid ELSE 0 END), 0) AS due,
              coalesce(sum(paid < total AND due_date < $today), 0) AS late, coalesce(sum(CASE WHEN paid < total AND due_date < $today THEN total - paid ELSE 0 END), 0) AS overdue,
              coalesce(sum(min(paid, total)), 0) AS settled
            FROM (SELECT i.grand_total AS total, i.due_date, {Billing.Data.Invoices.PaidSql} AS paid FROM invoices i WHERE i.status = 'Issued' AND i.invoice_date BETWEEN $from AND $to)
            """, x => (Paid: x.Number("paid"), Pending: x.Number("pending"), Due: x.Hundredths("due"), Late: x.Number("late"), Overdue: x.Hundredths("overdue"), Settled: x.Hundredths("settled")),
            ("$from", span.From), ("$to", span.To), ("$today", today)).Single();

        (string, object?)[] chart = [("$from", span.ChartFrom), ("$to", span.To)];
        var billed = connection.Query("""
            SELECT invoice_date AS day, sum(grand_total) AS total, count(*) AS n FROM invoices WHERE status = 'Issued' AND invoice_date BETWEEN $from AND $to GROUP BY day
            """, x => (Day: x.Text("day"), Total: x.Hundredths("total"), Count: x.Number("n")), chart).ToDictionary(x => x.Day);
        var received = connection.Query("SELECT paid_on AS day, sum(amount) AS total FROM payments WHERE voided_at IS NULL AND paid_on BETWEEN $from AND $to GROUP BY day",
            x => (Day: x.Text("day"), Total: x.Hundredths("total")), chart).ToDictionary(x => x.Day, x => x.Total);
        var days = Enumerable.Range(0, span.To.DayNumber - span.ChartFrom.DayNumber + 1).Select(i => span.ChartFrom.AddDays(i)).Select(d =>
        {
            var key = d.ToString("yyyy-MM-dd");
            var sale = billed.GetValueOrDefault(key);
            return new DayFigures(d, sale.Total, received.GetValueOrDefault(key), sale.Count);
        }).ToList();

        (string, object?)[] period = [("$from", span.From), ("$to", span.To)];
        return new PeriodFigures(span, Totals(span.From, span.To), comparable ? Totals(span.PreviousFrom, span.PreviousTo) : null,
            state.Paid, state.Pending, state.Due, state.Late, state.Overdue, state.Settled, days,
            connection.Query("""
                SELECT coalesce(t.name, CASE WHEN instr(l.description, char(10)) > 0 THEN substr(l.description, 1, instr(l.description, char(10)) - 1) ELSE l.description END) AS name, sum(l.taxable) AS amount, count(DISTINCT i.id) AS n FROM invoice_lines l
                JOIN invoices i ON i.id = l.invoice_id LEFT JOIN items t ON t.id = l.item_id
                WHERE i.status = 'Issued' AND i.invoice_date BETWEEN $from AND $to GROUP BY coalesce(t.name, CASE WHEN instr(l.description, char(10)) > 0 THEN substr(l.description, 1, instr(l.description, char(10)) - 1) ELSE l.description END) COLLATE NOCASE ORDER BY amount DESC LIMIT 5
                """, x => new Share(x.Text("name"), x.Hundredths("amount"), x.Number("n")), period),
            connection.Query("""
                SELECT c.id, c.name, sum(i.grand_total) AS amount, count(*) AS n FROM invoices i JOIN customers c ON c.id = i.customer_id
                WHERE i.status = 'Issued' AND i.invoice_date BETWEEN $from AND $to GROUP BY c.id ORDER BY amount DESC, c.name LIMIT 5
                """, x => new Share(x.Text("name"), x.Hundredths("amount"), x.Number("n"), x.Number("id")), period));
    }

    /// <summary>Money due by age and the invoices to collect first, both as of today and for every period.</summary>
    public (Ageing Due, IReadOnlyList<DueInvoice> ToCollect) Owed(Session session)
    {
        session.Require(Permission.ViewReports);
        using var connection = db.Open();
        return (Ageing(connection, null), connection.Query($"""
            SELECT *, due_date < $today AS late FROM {DueSql} WHERE balance > 0 ORDER BY coalesce(due_date < $today, 0) DESC, invoice_date, id LIMIT 5
            """, x => new DueInvoice(x.Number("id"), x.Text("number"), x.Text("customer_name"), x.Text("customer_phone"), x.Hundredths("balance"), (int)x.Number("days"), x.NumberOrNull("late") == 1),
            ("$today", db.Today)));
    }

    /// <summary>Overdue invoices, invoices falling due within a week, and drafts waiting.</summary>
    public Attention Attention(Session session)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        var due = connection.Query($"""
            SELECT coalesce(sum(due_date < $today), 0) AS late, coalesce(sum(CASE WHEN due_date < $today THEN balance ELSE 0 END), 0) AS overdue,
              coalesce(sum(due_date BETWEEN $today AND $week), 0) AS soon, coalesce(sum(CASE WHEN due_date BETWEEN $today AND $week THEN balance ELSE 0 END), 0) AS upcoming
            FROM {DueSql} WHERE balance > 0
            """, x => (Late: x.Number("late"), Overdue: x.Hundredths("overdue"), Soon: x.Number("soon"), Upcoming: x.Hundredths("upcoming")), ("$today", db.Today), ("$week", db.Today.AddDays(7))).Single();
        return new Attention(due.Late, due.Overdue, due.Soon, due.Upcoming, connection.Scalar<long>("SELECT count(*) FROM invoices WHERE status = 'Draft'"));
    }

    /// <summary>Every customer with the state of their account.</summary>
    public List<CustomerAccount> Accounts(Session session, string text = "", bool includeInactive = false)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        var year = FinancialYear.Of(db.Today);
        var sums = connection.Query($"""
            SELECT customer_id, count(*) AS n, max(invoice_date) AS last, sum(CASE WHEN invoice_date BETWEEN $from AND $to THEN total ELSE 0 END) AS billed,
              sum(balance) AS balance, sum(CASE WHEN due_date < $today THEN balance ELSE 0 END) AS overdue
            FROM (SELECT i.customer_id, i.invoice_date, i.due_date, i.grand_total AS total, i.grand_total - {Billing.Data.Invoices.PaidSql} AS balance FROM invoices i WHERE i.status = 'Issued')
            GROUP BY customer_id
            """, x => (Id: x.Number("customer_id"), Count: x.Number("n"), Last: x.Date("last"), Billed: x.Hundredths("billed"), Balance: x.Hundredths("balance"), Overdue: x.Hundredths("overdue")),
            ("$from", year.Start), ("$to", year.End), ("$today", db.Today)).ToDictionary(x => x.Id);
        return [.. new Customers(db).Search(session, text, includeInactive, 100_000)
            .Select(x => sums.TryGetValue(x.Id, out var sum) ? new CustomerAccount(x, sum.Count, sum.Billed, sum.Balance, sum.Overdue, sum.Last) : new CustomerAccount(x, 0, 0, 0, 0, null))];
    }

    public (Ageing Due, IReadOnlyList<MonthFigures> Months) Account(Session session, long customer)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        return (Ageing(connection, customer), Months(connection, FinancialYear.Of(db.Today).Start, customer));
    }

    private Ageing Ageing(SqliteConnection connection, long? customer)
    {
        var (amounts, counts) = (new decimal[4], new long[4]);
        var rows = connection.Query($"""
            SELECT CASE WHEN days <= 30 THEN 0 WHEN days <= 60 THEN 1 WHEN days <= 90 THEN 2 ELSE 3 END AS bucket, count(*) AS n, sum(balance) AS total
            FROM {DueSql} WHERE balance > 0 AND ($customer IS NULL OR customer_id = $customer) GROUP BY bucket
            """, x => (Bucket: x.Number("bucket"), Count: x.Number("n"), Total: x.Hundredths("total")), ("$today", db.Today), ("$customer", customer));
        foreach (var row in rows) (amounts[row.Bucket], counts[row.Bucket]) = (row.Total, row.Count);
        return new Ageing(amounts, counts);
    }

    /// <summary>The twelve months of a financial year. Months still to come are zero.</summary>
    private static List<MonthFigures> Months(SqliteConnection connection, DateOnly start, long? customer)
    {
        (string, object?)[] values = [("$from", start), ("$to", start.AddYears(1).AddDays(-1)), ("$customer", customer)];
        Dictionary<string, decimal> Sums(string sql) => connection.Query(sql, x => (Month: x.Text("month"), Total: x.Hundredths("total")), values).ToDictionary(x => x.Month, x => x.Total);
        var billed = Sums("""
            SELECT substr(invoice_date, 1, 7) AS month, sum(grand_total) AS total FROM invoices
            WHERE status = 'Issued' AND invoice_date BETWEEN $from AND $to AND ($customer IS NULL OR customer_id = $customer) GROUP BY month
            """);
        var received = Sums("""
            SELECT substr(p.paid_on, 1, 7) AS month, sum(p.amount) AS total FROM payments p JOIN invoices i ON i.id = p.invoice_id
            WHERE p.voided_at IS NULL AND p.paid_on BETWEEN $from AND $to AND ($customer IS NULL OR i.customer_id = $customer) GROUP BY month
            """);
        return [.. Enumerable.Range(0, 12).Select(i => start.AddMonths(i)).Select(x => new MonthFigures(x, billed.GetValueOrDefault(x.ToString("yyyy-MM")), received.GetValueOrDefault(x.ToString("yyyy-MM"))))];
    }
}
