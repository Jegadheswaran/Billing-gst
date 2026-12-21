using System.Diagnostics;
using Billing.Core;
using Billing.Data;
using Xunit;
using Xunit.Abstractions;

namespace Billing.Tests;

/// <summary>Several years of work: 10,000 invoices with 30,000 lines. Every screen must still answer at once.</summary>
public sealed class LoadTests(ITestOutputHelper output)
{
    [Fact]
    public void Ten_thousand_invoices_stay_fast()
    {
        using var w = new Workspace();
        var line = w.Input().Lines[0];
        w.Invoices.Issue(w.Admin, w.Input() with { Lines = [line, line, line] });
        using (var db = w.Db.Open())
        {
            object? Run(string sql)
            {
                using var command = db.CreateCommand();
                command.CommandText = sql;
                return command.ExecuteScalar();
            }
            string Columns(string table, string skip) => string.Join(", ", ((string)Run($"SELECT group_concat(name) FROM pragma_table_info('{table}')")!).Split(',').Where(x => !skip.Split(' ').Contains(x)));
            Run("BEGIN");
            var same = Columns("invoices", "id number invoice_date submission_token");
            Run($"WITH RECURSIVE n(i) AS (SELECT 2 UNION ALL SELECT i + 1 FROM n WHERE i < 10000) INSERT INTO invoices (id, number, invoice_date, submission_token, {same}) SELECT i, 'OLD-' || i, date('2023-04-01', (i / 8) || ' days'), 'load-' || i, {same} FROM n, invoices WHERE invoices.id = 1");
            same = Columns("invoice_lines", "id invoice_id");
            Run($"INSERT INTO invoice_lines (invoice_id, {same}) SELECT i.id, {string.Join(", ", same.Split(", ").Select(x => "l." + x))} FROM invoices i, invoice_lines l WHERE i.id > 1 AND l.invoice_id = 1");
            Run("INSERT INTO payments (invoice_id, paid_on, amount, method, reference, submission_token, created_by, created_at) SELECT id, invoice_date, grand_total, 'Upi', '', 'load-' || id, 1, created_at FROM invoices WHERE id > 1 AND id % 10 > 0");
            Run("COMMIT");
        }
        var slow = new List<string>();
        void Time(string what, int limit, Action work)
        {
            work(); // the first call also loads code, which is not what is measured
            var watch = Stopwatch.StartNew();
            work();
            output.WriteLine($"{watch.ElapsedMilliseconds,5} ms  {what}");
            if (watch.ElapsedMilliseconds > limit) slow.Add($"{what}: {watch.ElapsedMilliseconds} ms, limit {limit}");
        }
        var reports = new Reports(w.Db);
        Assert.Equal(10000, w.Invoices.Search(w.Admin, new(Limit: 20000)).Count);
        Time("first page of invoices", 300, () => w.Invoices.Search(w.Admin, new(Limit: 200)));
        Time("search by number", 300, () => Assert.Single(w.Invoices.Search(w.Admin, new(Text: "OLD-9999", Limit: 200))));
        Time("unpaid invoices", 300, () => w.Invoices.Search(w.Admin, new(Limit: 200, View: InvoiceView.Due)));
        Time("home page", 500, () => new Insights(w.Db).Dashboard(w.Admin));
        Time("dashboard, this month", 500, () => new Insights(w.Db).Period(w.Admin, Span.For(PeriodKind.Month, w.Db.Today)));
        Time("dashboard, financial year", 500, () => new Insights(w.Db).Period(w.Admin, Span.For(PeriodKind.Year, w.Db.Today)));
        Time("dashboard, four years", 800, () => new Insights(w.Db).Period(w.Admin, Span.For(PeriodKind.Custom, w.Db.Today, new(2023, 4, 1), new(2027, 3, 31))));
        Time("money due and collect first", 500, () => new Insights(w.Db).Owed(w.Admin));
        Time("alerts", 300, () => new Insights(w.Db).Attention(w.Admin));
        Time("counts on the tabs", 300, () => w.Invoices.Counts(w.Admin, new()));
        Time("totals below the list", 300, () => w.Invoices.Summarise(w.Admin, new()));
        Time("sorted by balance", 300, () => w.Invoices.Search(w.Admin, new(Limit: 50, Sort: InvoiceSort.Balance)));
        Time("customer accounts", 500, () => new Insights(w.Db).Accounts(w.Admin));
        foreach (var kind in Enum.GetValues<ReportKind>()) Time($"{kind}, all years", 1500, () => reports.Run(w.Admin, kind, new(2023, 4, 1), new(2027, 3, 31)));
        Time("save an invoice", 500, () => w.Invoices.Issue(w.Admin, w.Input()));
        Time("make a backup", 5000, () => w.Backups.CreateDaily(refresh: true));
        Assert.True(slow.Count == 0, string.Join("\n", slow));
    }
}
