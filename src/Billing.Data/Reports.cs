using System.Globalization;
using System.Text;
using Billing.Core;
using Microsoft.Data.Sqlite;

namespace Billing.Data;

public enum ReportKind { SalesRegister, MonthlySales, GstByRate, HsnSummary, CustomerBalances, PaymentsReceived }
public enum ReportValue { Text, Money, Count, Quantity }

public sealed record ReportColumn(string Name, ReportValue Value = ReportValue.Text);

/// <summary>A finished report. Money and counts have a total, worked out from the rows shown.</summary>
public sealed record ReportTable(IReadOnlyList<ReportColumn> Columns, IReadOnlyList<object?[]> Rows)
{
    public object?[] Totals { get; } =
    [
        .. Columns.Select((column, i) => column.Value switch
        {
            ReportValue.Money => Rows.Sum(x => (decimal?)x[i] ?? 0),
            ReportValue.Count => (object)Rows.Sum(x => (long)x[i]!),
            _ => i == 0 ? "Total" : null,
        }),
    ];

    public string ToCsv()
    {
        static string Cell(object? value) => value switch
        {
            null => "",
            decimal number => number.ToString(CultureInfo.InvariantCulture),
            DateOnly date => date.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture),
            string text => Quote(text),
            _ => value.ToString()!,
        };
        // A leading = + - or @ would make a spreadsheet run the text as a formula.
        static string Quote(string text) => $"\"{(text.Length > 0 && "=+-@\t\r".Contains(text[0]) ? "'" : "")}{text.Replace("\"", "\"\"")}\"";
        var lines = Rows.Append(Totals).Select(row => string.Join(',', row.Select(Cell))).Prepend(string.Join(',', Columns.Select(x => Quote(x.Name))));
        return new StringBuilder().AppendJoin("\r\n", lines).Append("\r\n").ToString();
    }
}

/// <summary>Cancelled invoices and drafts never count as sales.</summary>
public sealed class Reports(Database db)
{
    private const ReportValue Text = ReportValue.Text, Amount = ReportValue.Money, Number = ReportValue.Count;

    /// <summary>Customer balances ignore the period, because they show what is owed today.</summary>
    public ReportTable Run(Session session, ReportKind kind, DateOnly from, DateOnly to)
    {
        session.Require(Permission.ViewReports);
        if (to < from) throw new BillingException("The end date cannot be before the start date.");
        using var connection = db.Open();
        (string, object?)[] period = [("$from", from), ("$to", to), ("$today", db.Today)];
        return kind switch
        {
            ReportKind.SalesRegister => SalesRegister(connection, period),
            ReportKind.MonthlySales => MonthlySales(connection, period),
            ReportKind.GstByRate => GstByRate(connection, period),
            ReportKind.HsnSummary => HsnSummary(connection, period),
            ReportKind.CustomerBalances => CustomerBalances(connection, period),
            _ => PaymentsReceived(connection, period),
        };
    }

    public static string Show(PaymentMethod method) => method switch { PaymentMethod.Upi => "UPI", PaymentMethod.BankTransfer => "Bank transfer", _ => method.ToString() };

    private static ReportColumn[] Columns(params (string Name, ReportValue Value)[] columns) => [.. columns.Select(x => new ReportColumn(x.Name, x.Value))];

    private static ReportTable SalesRegister(SqliteConnection connection, (string, object?)[] period) => new(
        Columns(("Date", Text), ("Invoice", Text), ("Customer", Text), ("GSTIN", Text), ("Place of supply", Text), ("Taxable", Amount), ("CGST", Amount), ("SGST", Amount),
            ("IGST", Amount), ("Round off", Amount), ("Total", Amount), ("Status", Text)),
        connection.Query("SELECT * FROM invoices WHERE status <> 'Draft' AND invoice_date BETWEEN $from AND $to ORDER BY invoice_date, id", x =>
        {
            var cancelled = x.Choice<InvoiceStatus>("status") == InvoiceStatus.Cancelled;
            decimal Value(string column) => cancelled ? 0 : x.Hundredths(column);
            return new object?[]
            {
                x.Date("invoice_date"), x.Text("number"), x.Text("customer_name"), x.Text("customer_gstin"), Gst.States[x.Text("place_of_supply")], Value("taxable"), Value("cgst"),
                Value("sgst"), Value("igst"), Value("round_off"), Value("grand_total"), cancelled ? "Cancelled" : "Issued",
            };
        }, period));

    private static ReportTable MonthlySales(SqliteConnection connection, (string, object?)[] period) => new(
        Columns(("Month", Text), ("Invoices", Number), ("Taxable", Amount), ("GST", Amount), ("Total", Amount)),
        connection.Query("""
            SELECT substr(invoice_date, 1, 7) || '-01' AS month, count(*) AS invoices, sum(taxable) AS taxable, sum(cgst + sgst + igst) AS tax, sum(grand_total) AS total
            FROM invoices WHERE status = 'Issued' AND invoice_date BETWEEN $from AND $to GROUP BY month ORDER BY month
            """, x => new object?[] { x.Date("month").ToString("MMMM yyyy", CultureInfo.InvariantCulture), x.Number("invoices"), x.Hundredths("taxable"), x.Hundredths("tax"), x.Hundredths("total") }, period));

    /// <summary>Uses each invoice's own split, so the columns add up to the sales register to the paisa.</summary>
    private static ReportTable GstByRate(SqliteConnection connection, (string, object?)[] period)
    {
        var lines = connection.Query("""
            SELECT i.id, i.customer_gstin <> '' AS registered, i.supply_type, i.cgst, l.gst_bp, l.taxable, l.tax FROM invoices i JOIN invoice_lines l ON l.invoice_id = i.id
            WHERE i.status = 'Issued' AND i.invoice_date BETWEEN $from AND $to
            """, x => (Key: (Id: x.Number("id"), Registered: x.Flag("registered"), Supply: x.Choice<SupplyType>("supply_type"), Cgst: x.Hundredths("cgst")),
                Line: new LineResult(0, 0, 0, x.Hundredths("taxable"), x.Hundredths("gst_bp"), x.Hundredths("tax"), 0)), period);
        var rows = lines.GroupBy(x => x.Key, x => x.Line).SelectMany(x => InvoiceCalculator.Summarise([.. x], x.Key.Cgst, x.Key.Supply).Select(row => (x.Key, Row: row)));
        return new ReportTable(
            Columns(("Customers", Text), ("Supply", Text), ("GST %", ReportValue.Quantity), ("Taxable", Amount), ("CGST", Amount), ("SGST", Amount), ("IGST", Amount), ("Total GST", Amount)),
            [.. rows.GroupBy(x => (x.Key.Registered, x.Key.Supply, x.Row.Rate)).OrderByDescending(x => x.Key.Registered).ThenBy(x => x.Key.Supply).ThenBy(x => x.Key.Rate).Select(x => new object?[]
            {
                x.Key.Registered ? "With GSTIN (B2B)" : "Without GSTIN (B2C)", x.Key.Supply == SupplyType.IntraState ? "Within the state" : "Other states", x.Key.Rate,
                x.Sum(y => y.Row.Taxable), x.Sum(y => y.Row.Cgst), x.Sum(y => y.Row.Sgst), x.Sum(y => y.Row.Igst), x.Sum(y => y.Row.Tax),
            })]);
    }

    private static ReportTable HsnSummary(SqliteConnection connection, (string, object?)[] period) => new(
        Columns(("HSN / SAC", Text), ("Unit", Text), ("GST %", ReportValue.Quantity), ("Quantity", ReportValue.Quantity), ("Taxable", Amount), ("GST", Amount), ("Total", Amount)),
        connection.Query("""
            SELECT l.hsn_sac, l.unit, l.gst_bp, sum(l.quantity) AS quantity, sum(l.taxable) AS taxable, sum(l.tax) AS tax, sum(l.total) AS total
            FROM invoices i JOIN invoice_lines l ON l.invoice_id = i.id WHERE i.status = 'Issued' AND i.invoice_date BETWEEN $from AND $to
            GROUP BY l.hsn_sac, l.unit, l.gst_bp ORDER BY l.hsn_sac, l.unit, l.gst_bp
            """, x => new object?[]
            {
                x.Text("hsn_sac") is { Length: > 0 } code ? code : "Not entered", x.Text("unit"), x.Hundredths("gst_bp"), x.Number("quantity") / 1000m, x.Hundredths("taxable"), x.Hundredths("tax"), x.Hundredths("total"),
            }, period));

    private static ReportTable CustomerBalances(SqliteConnection connection, (string, object?)[] period) => new(
        Columns(("Customer", Text), ("Phone", Text), ("Invoices due", Number), ("Oldest invoice", Text), ("Overdue", Amount), ("Balance", Amount)),
        connection.Query($"""
            SELECT c.name, c.phone, count(*) AS invoices, min(b.invoice_date) AS oldest, sum(CASE WHEN b.due_date < $today THEN b.balance ELSE 0 END) AS overdue, sum(b.balance) AS balance
            FROM (SELECT i.customer_id, i.invoice_date, i.due_date, i.grand_total - {Invoices.PaidSql} AS balance FROM invoices i WHERE i.status = 'Issued') b
            JOIN customers c ON c.id = b.customer_id WHERE b.balance > 0 GROUP BY c.id ORDER BY balance DESC, c.name
            """, x => new object?[] { x.Text("name"), x.Text("phone"), x.Number("invoices"), x.Date("oldest"), x.Hundredths("overdue"), x.Hundredths("balance") }, period));

    private static ReportTable PaymentsReceived(SqliteConnection connection, (string, object?)[] period) => new(
        Columns(("Date", Text), ("Invoice", Text), ("Customer", Text), ("Method", Text), ("Reference", Text), ("Amount", Amount)),
        connection.Query("""
            SELECT p.*, i.number, i.customer_name FROM payments p JOIN invoices i ON i.id = p.invoice_id
            WHERE p.voided_at IS NULL AND p.paid_on BETWEEN $from AND $to ORDER BY p.paid_on, p.id
            """, x => new object?[] { x.Date("paid_on"), x.Text("number"), x.Text("customer_name"), Show(x.Choice<PaymentMethod>("method")), x.Text("reference"), x.Hundredths("amount") }, period));
}
