using System.Text.Json;
using Billing.Core;
using Microsoft.Data.Sqlite;

namespace Billing.Data;

public enum InvoiceStatus { Draft, Issued, Cancelled }
public enum WorkType { JobWork, Supply }
public enum PaymentMethod { Cash, Upi, Card, BankTransfer, Cheque }
public enum PaymentState { None, Unpaid, PartPaid, Paid, Overdue }

/// <param name="Description">The item's name, as printed on the invoice.</param>
/// <param name="Details">The item's description, printed smaller below the name. It is kept in the same column as the name, after a line break, so earlier databases need no change.</param>
/// <param name="PartNumber">Part number, material and sizes (in millimetres) were entered on invoices made before 21 December 2026. They are kept and printed, but no longer entered.</param>
public sealed record InvoiceLine(
    string Description, string Unit, decimal Quantity, decimal Rate, decimal GstRate, decimal DiscountPercent = 0, string HsnSac = "",
    long? ItemId = null, string PartNumber = "", string Material = "", decimal? Thickness = null, decimal? Length = null, decimal? Width = null, string Details = "")
{
    internal string Stored => Details.Trim().Length == 0 ? Description.ReplaceLineEndings(" ").Trim() : $"{Description.ReplaceLineEndings(" ").Trim()}\n{Details.ReplaceLineEndings(" ").Trim()}";

    internal static (string Name, string Details) Split(string stored) =>
        stored.IndexOf('\n') is var at and >= 0 ? (stored[..at], stored[(at + 1)..]) : (stored, "");
}

/// <summary>What the user fills in. Amounts are always worked out by the application, never taken from a screen.</summary>
/// <param name="SubmissionToken">Made once when the screen opens. Saving twice with the same token stores one invoice.</param>
public sealed record InvoiceInput(
    long CustomerId, DateOnly Date, WorkType WorkType, IReadOnlyList<InvoiceLine> Lines, string SubmissionToken,
    string? PlaceOfSupply = null, DateOnly? DueDate = null, PricingMode Pricing = PricingMode.GstExtra,
    DiscountType DiscountType = DiscountType.Percent, decimal DiscountValue = 0, bool RoundToRupee = true,
    string PoNumber = "", string ChallanNumber = "", string VehicleNumber = "", string Notes = "");

public sealed record Invoice(
    long Id, string? Number, InvoiceStatus Status, int Revision, InvoiceInput Input, Customer Customer, Company Company, SupplyType Supply,
    InvoiceTotals Totals, decimal Paid, PaymentState PaymentState, string? CancelReason)
{
    public decimal Balance => Status == InvoiceStatus.Issued ? Totals.GrandTotal - Paid : 0;
}

public sealed record InvoiceRow(long Id, string? Number, InvoiceStatus Status, DateOnly Date, string CustomerName, decimal Total, decimal Paid, PaymentState PaymentState)
{
    public decimal Balance => Status == InvoiceStatus.Issued ? Total - Paid : 0;
}

public enum InvoiceView { All, Draft, Due, Overdue, Paid, Cancelled }

public sealed record InvoiceFilter(
    string Text = "", DateOnly? From = null, DateOnly? To = null, InvoiceStatus? Status = null, long? CustomerId = null,
    decimal? Minimum = null, decimal? Maximum = null, bool OldestFirst = false, int Limit = 100, int Offset = 0,
    InvoiceView View = InvoiceView.All, InvoiceSort Sort = InvoiceSort.Date, int? MinimumAge = null, int? MaximumAge = null);

public enum InvoiceSort { Date, Number, Customer, Total, Balance }

public sealed record Payment(long Id, DateOnly PaidOn, decimal Amount, PaymentMethod Method, string Reference, bool Voided, string? VoidReason);

public sealed class Invoices(Database db)
{
    internal const string PaidSql = "(SELECT coalesce(sum(p.amount), 0) FROM payments p WHERE p.invoice_id = i.id AND p.voided_at IS NULL)";

    public Invoice SaveDraft(Session session, InvoiceInput input) => Create(session, input, issue: false, number: null);

    /// <summary>Issues a new invoice. Without a number, the next one in the series is used.</summary>
    public Invoice Issue(Session session, InvoiceInput input, string? number = null) => Create(session, input, issue: true, number);

    private Invoice Create(Session session, InvoiceInput input, bool issue, string? number)
    {
        session.Require(Permission.EditInvoices);
        if (string.IsNullOrWhiteSpace(input.SubmissionToken)) throw new ArgumentException("A submission token is required.", nameof(input));
        return db.Write(connection =>
        {
            if (connection.Scalar<long?>("SELECT id FROM invoices WHERE submission_token = $token", ("$token", input.SubmissionToken)) is { } existing)
                return Load(connection, existing);
            var prepared = Prepare(connection, input, previous: null);
            var final = issue ? TakeNumber(connection, input.Date, number) : null;
            var values = Values(prepared, final, issue ? InvoiceStatus.Issued : InvoiceStatus.Draft);
            var id = connection.Insert($"""
                INSERT INTO invoices ({string.Join(", ", values.Select(x => x.Name[1..]))}, submission_token, created_by, created_at, updated_at)
                VALUES ({string.Join(", ", values.Select(x => x.Name))}, $token, $user, $now, $now)
                """, [.. values, ("$token", input.SubmissionToken), ("$user", session.UserId), ("$now", db.Now)]);
            SaveLines(connection, id, prepared);
            db.Audit(connection, session, issue ? "invoice issued" : "draft saved", final ?? $"draft {id}", prepared.Totals.GrandTotal.ToString("0.00"));
            return Load(connection, id);
        });
    }

    /// <summary>Changes a draft or an issued invoice. The earlier version is kept. Refused if someone else changed it first.</summary>
    public Invoice Update(Session session, long id, int revision, InvoiceInput input, bool issue = false, string? number = null)
    {
        session.Require(Permission.EditInvoices);
        return db.Write(connection =>
        {
            var current = Load(connection, id);
            if (current.Revision != revision) throw new BillingException("This invoice was changed after you opened it. Open it again to see the latest version.");
            if (current.Status == InvoiceStatus.Cancelled) throw new BillingException("A cancelled invoice cannot be changed.");
            if (current.Status == InvoiceStatus.Issued && FinancialYear.Of(current.Input.Date) != FinancialYear.Of(input.Date))
                throw new BillingException($"{current.Number} belongs to financial year {FinancialYear.Of(current.Input.Date).Label}. Its date must stay in that year.");

            var prepared = Prepare(connection, input, current);
            if (prepared.Totals.GrandTotal < current.Paid)
                throw new BillingException($"₹{current.Paid:0.00} has already been received. The total cannot be less than that.");

            connection.Execute("INSERT INTO invoice_history (invoice_id, revision, snapshot, replaced_by, replaced_at) VALUES ($id, $revision, $snapshot, $user, $now)",
                ("$id", id), ("$revision", revision), ("$snapshot", JsonSerializer.Serialize(current)), ("$user", session.UserId), ("$now", db.Now));
            var final = current.Number ?? (issue ? TakeNumber(connection, input.Date, number) : null);
            var values = Values(prepared, final, final is null ? InvoiceStatus.Draft : InvoiceStatus.Issued);
            connection.Execute($"""
                UPDATE invoices SET {string.Join(", ", values.Select(x => $"{x.Name[1..]} = {x.Name}"))}, revision = revision + 1, updated_at = $now WHERE id = $id
                """, [.. values, ("$now", db.Now), ("$id", id)]);
            connection.Execute("DELETE FROM invoice_lines WHERE invoice_id = $id", ("$id", id));
            SaveLines(connection, id, prepared);
            db.Audit(connection, session, current.Number is null && final is not null ? "invoice issued" : "invoice changed", final ?? $"draft {id}",
                $"{current.Totals.GrandTotal:0.00} to {prepared.Totals.GrandTotal:0.00}");
            return Load(connection, id);
        });
    }

    /// <summary>Cancels an issued invoice. It keeps its number and stays visible.</summary>
    public Invoice Cancel(Session session, long id, string reason)
    {
        session.Require(Permission.CancelInvoices);
        if (string.IsNullOrWhiteSpace(reason)) throw new BillingException("Enter the reason for cancelling.");
        return db.Write(connection =>
        {
            var invoice = Load(connection, id);
            if (invoice.Status != InvoiceStatus.Issued) throw new BillingException("Only an issued invoice can be cancelled.");
            if (invoice.Paid > 0) throw new BillingException("This invoice has payments. Void them before cancelling it.");
            connection.Execute("UPDATE invoices SET status = 'Cancelled', cancelled_at = $now, cancel_reason = $reason, revision = revision + 1, updated_at = $now WHERE id = $id",
                ("$now", db.Now), ("$reason", reason.Trim()), ("$id", id));
            db.Audit(connection, session, "invoice cancelled", invoice.Number!, reason.Trim());
            return Load(connection, id);
        });
    }

    /// <summary>
    /// Why this invoice cannot be deleted, or null when it can. A draft can always be deleted. An issued or cancelled invoice only when it is the
    /// newest of its series, so that the invoice numbers keep running without a gap. Any other is cancelled instead.
    /// </summary>
    public string? WhyNotDelete(Session session, long id)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        return WhyNotDelete(connection, session, Load(connection, id));
    }

    /// <summary>The numbers of the invoices that can be deleted: the newest of each series.</summary>
    public IReadOnlySet<string> Deletable(Session session)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        var format = CompanyStore.ReadFormat(connection);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var numbers = connection.Query("SELECT number, invoice_date FROM invoices WHERE number IS NOT NULL", x => (Number: x.Text("number"), Date: x.Date("invoice_date")));
        foreach (var series in numbers.GroupBy(x => format.SeriesFor(x.Date)))
        {
            var last = CompanyStore.LastUsed(connection, format, series.First().Date);
            if (series.FirstOrDefault(x => format.CounterOf(x.Date, x.Number) == last) is { Number: { } newest }) found.Add(newest);
        }
        return found;
    }

    private static string? WhyNotDelete(SqliteConnection connection, Session session, Invoice invoice)
    {
        if (invoice.Status == InvoiceStatus.Draft) return session.Role.Allows(Permission.EditInvoices) ? null : "You are not allowed to delete drafts.";
        if (!session.Role.Allows(Permission.CancelInvoices)) return "You are not allowed to delete invoices.";
        var format = CompanyStore.ReadFormat(connection);
        var counter = format.CounterOf(invoice.Input.Date, invoice.Number!);
        if (counter is null || counter != CompanyStore.LastUsed(connection, format, invoice.Input.Date))
            return $"Only the newest invoice of a series can be deleted, so the invoice numbers run without a gap. Cancel {invoice.Number} instead: it stays in your records, marked as cancelled.";
        return null;
    }

    /// <summary>
    /// Deletes a draft, or the newest issued or cancelled invoice with its payments. The next invoice then takes its number again.
    /// The record of the deletion stays in the audit log. The PDF is removed by <see cref="InvoiceFiles.RemovePdf"/> after this succeeds.
    /// </summary>
    public Invoice Delete(Session session, long id)
    {
        session.Require(Permission.EditInvoices);
        return db.Write(connection =>
        {
            var invoice = Load(connection, id);
            if (WhyNotDelete(connection, session, invoice) is { } reason) throw new BillingException(reason);
            if (invoice.Number is { } number)
            {
                var format = CompanyStore.ReadFormat(connection);
                var counter = format.CounterOf(invoice.Input.Date, number)!.Value;
                var payments = connection.Execute("DELETE FROM payments WHERE invoice_id = $id", ("$id", id));
                // The database refuses to delete an issued invoice without this permit, so nothing else can do it by mistake.
                connection.Execute("INSERT INTO invoice_delete_permit (invoice_id) VALUES ($id)", ("$id", id));
                connection.Execute("DELETE FROM invoices WHERE id = $id", ("$id", id));
                connection.Execute("DELETE FROM invoice_delete_permit WHERE invoice_id = $id", ("$id", id));
                CompanyStore.SaveLastUsed(connection, format.SeriesFor(invoice.Input.Date), counter - 1);
                db.Audit(connection, session, "invoice deleted", number, $"{invoice.Totals.GrandTotal:0.00}, {invoice.Customer.Name}, {payments} payment(s) removed");
            }
            else
            {
                connection.Execute("DELETE FROM invoices WHERE id = $id", ("$id", id));
                db.Audit(connection, session, "draft discarded", $"draft {id}");
            }
            return invoice;
        });
    }

    public void DiscardDraft(Session session, long id)
    {
        session.Require(Permission.EditInvoices);
        db.Write(connection =>
        {
            if (Load(connection, id).Status != InvoiceStatus.Draft) throw new BillingException("Only a draft can be discarded.");
            connection.Execute("DELETE FROM invoices WHERE id = $id", ("$id", id));
            db.Audit(connection, session, "draft discarded", $"draft {id}");
        });
    }

    public Invoice Get(Session session, long id)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        return Load(connection, id);
    }

    public List<InvoiceRow> Search(Session session, InvoiceFilter filter)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        var direction = filter.OldestFirst ? "ASC" : "DESC";
        var order = filter.Sort switch
        {
            InvoiceSort.Number => $"length(i.number) {direction}, i.number {direction}", // INV-99 comes before INV-100
            InvoiceSort.Customer => $"i.customer_name COLLATE NOCASE {direction}, i.invoice_date DESC",
            InvoiceSort.Total => $"i.grand_total {direction}",
            InvoiceSort.Balance => $"CASE WHEN i.status = 'Issued' THEN i.grand_total - {PaidSql} ELSE 0 END {direction}",
            _ => $"i.invoice_date {direction}",
        } + $", i.id {direction}";
        var (where, values) = Conditions(filter);
        return connection.Query($"SELECT i.*, {PaidSql} AS paid FROM invoices i WHERE {where} ORDER BY {order} LIMIT $limit OFFSET $offset",
            x => new InvoiceRow(x.Number("id"), x.TextOrNull("number"), x.Choice<InvoiceStatus>("status"), x.Date("invoice_date"), x.Text("customer_name"),
                x.Hundredths("grand_total"), x.Hundredths("paid"), StateOf(x)),
            [.. values, ("$limit", filter.Limit), ("$offset", filter.Offset)]);
    }

    /// <summary>Counts and totals for every invoice that matches. Cancelled invoices and drafts add nothing to the money.</summary>
    public InvoiceSummary Summarise(Session session, InvoiceFilter filter)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        var (where, values) = Conditions(filter);
        return connection.Query($"""
            SELECT count(*) AS n, coalesce(sum(CASE WHEN status = 'Issued' THEN grand_total END), 0) AS total, coalesce(sum(CASE WHEN status = 'Issued' THEN grand_total - paid END), 0) AS balance
            FROM (SELECT i.status, i.grand_total, {PaidSql} AS paid FROM invoices i WHERE {where})
            """, x => new InvoiceSummary(x.Number("n"), x.Hundredths("total"), x.Hundredths("balance")), values).Single();
    }

    /// <summary>How many invoices each view would show with the other filters unchanged.</summary>
    public IReadOnlyDictionary<InvoiceView, long> Counts(Session session, InvoiceFilter filter)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        var (where, values) = Conditions(filter with { View = InvoiceView.All });
        static string Sum(string condition) => $"coalesce(sum(CASE WHEN {condition} THEN 1 END), 0)";
        const string due = "status = 'Issued' AND grand_total > paid";
        return connection.Query($"""
            SELECT count(*) AS n, {Sum("status = 'Draft'")} AS draft, {Sum("status = 'Cancelled'")} AS cancelled, {Sum(due)} AS due, {Sum(due + " AND due_date < $today")} AS overdue,
              {Sum("status = 'Issued' AND grand_total <= paid")} AS settled
            FROM (SELECT i.status, i.grand_total, i.due_date, {PaidSql} AS paid FROM invoices i WHERE {where})
            """, x => new Dictionary<InvoiceView, long>
            {
                [InvoiceView.All] = x.Number("n"), [InvoiceView.Draft] = x.Number("draft"), [InvoiceView.Cancelled] = x.Number("cancelled"),
                [InvoiceView.Due] = x.Number("due"), [InvoiceView.Overdue] = x.Number("overdue"), [InvoiceView.Paid] = x.Number("settled"),
            }, values).Single();
    }

    private (string Where, (string, object?)[] Values) Conditions(InvoiceFilter filter)
    {
        var view = filter.View switch
        {
            InvoiceView.Draft => "i.status = 'Draft'",
            InvoiceView.Cancelled => "i.status = 'Cancelled'",
            InvoiceView.Due => $"i.status = 'Issued' AND i.grand_total > {PaidSql}",
            InvoiceView.Overdue => $"i.status = 'Issued' AND i.due_date < $today AND i.grand_total > {PaidSql}",
            InvoiceView.Paid => $"i.status = 'Issued' AND i.grand_total <= {PaidSql}",
            _ => "1",
        };
        return ($"""
            {view} AND ($from IS NULL OR i.invoice_date >= $from) AND ($to IS NULL OR i.invoice_date <= $to) AND ($status IS NULL OR i.status = $status)
              AND ($customer IS NULL OR i.customer_id = $customer) AND ($min IS NULL OR i.grand_total >= $min) AND ($max IS NULL OR i.grand_total <= $max)
              AND (i.number LIKE $text ESCAPE '\' OR i.customer_name LIKE $text ESCAPE '\' OR i.po_number LIKE $text ESCAPE '\' OR $text = '%%')
              AND ($youngest IS NULL OR i.invoice_date <= $youngest) AND ($oldest IS NULL OR i.invoice_date >= $oldest)
            """,
            [("$from", filter.From), ("$to", filter.To), ("$status", filter.Status), ("$customer", filter.CustomerId),
            ("$min", filter.Minimum is { } min ? Money.ToPaise(min) : null), ("$max", filter.Maximum is { } max ? Money.ToPaise(max) : null),
            ("$text", SqliteExtensions.LikePattern(filter.Text)), ("$today", db.Today),
            ("$youngest", filter.MinimumAge is { } least ? db.Today.AddDays(-least) : null), ("$oldest", filter.MaximumAge is { } most ? db.Today.AddDays(-most) : null)]);
    }

    public Invoice RecordPayment(Session session, long invoiceId, DateOnly paidOn, decimal amount, PaymentMethod method, string reference, string submissionToken)
    {
        session.Require(Permission.RecordPayments);
        if (amount <= 0) throw new BillingException("Enter the amount received.");
        if (paidOn > db.Today) throw new BillingException("The payment date cannot be in the future.");
        return db.Write(connection =>
        {
            var invoice = Load(connection, invoiceId);
            if (connection.Scalar<long>("SELECT count(*) FROM payments WHERE submission_token = $token", ("$token", submissionToken)) > 0) return invoice;
            if (invoice.Status != InvoiceStatus.Issued) throw new BillingException("Payments can be recorded only on an issued invoice.");
            if (amount > invoice.Balance) throw new BillingException($"Only ₹{invoice.Balance:0.00} is still due on this invoice.");
            connection.Execute("""
                INSERT INTO payments (invoice_id, paid_on, amount, method, reference, submission_token, created_by, created_at)
                VALUES ($invoice, $on, $amount, $method, $reference, $token, $user, $now)
                """, ("$invoice", invoiceId), ("$on", paidOn), ("$amount", Money.ToPaise(amount)), ("$method", method), ("$reference", reference.Trim()),
                ("$token", submissionToken), ("$user", session.UserId), ("$now", db.Now));
            db.Audit(connection, session, "payment recorded", invoice.Number!, $"{amount:0.00} {method}");
            return Load(connection, invoiceId);
        });
    }

    /// <summary>Marks a payment as void. It stays in the records with the reason.</summary>
    public void VoidPayment(Session session, long paymentId, string reason)
    {
        session.Require(Permission.CancelInvoices);
        if (string.IsNullOrWhiteSpace(reason)) throw new BillingException("Enter the reason.");
        db.Write(connection =>
        {
            if (connection.Execute("UPDATE payments SET voided_at = $now, void_reason = $reason WHERE id = $id AND voided_at IS NULL",
                    ("$now", db.Now), ("$reason", reason.Trim()), ("$id", paymentId)) == 0)
                throw new BillingException("This payment is already void or no longer exists.");
            db.Audit(connection, session, "payment voided", paymentId.ToString(), reason.Trim());
        });
    }

    public List<Payment> Payments(Session session, long invoiceId)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        return connection.Query("SELECT * FROM payments WHERE invoice_id = $id ORDER BY paid_on, id", x => new Payment(x.Number("id"), x.Date("paid_on"),
            x.Hundredths("amount"), x.Choice<PaymentMethod>("method"), x.Text("reference"), x.TextOrNull("voided_at") is not null, x.TextOrNull("void_reason")), ("$id", invoiceId));
    }

    private sealed record Prepared(InvoiceInput Input, Customer Customer, Company Company, string Place, SupplyType Supply, InvoiceTotals Totals);

    private static Prepared Prepare(SqliteConnection connection, InvoiceInput input, Invoice? previous)
    {
        if (input.Lines.Count == 0) throw new BillingException("Add at least one line to the invoice.");
        if (input.DueDate < input.Date) throw new BillingException("The due date cannot be before the invoice date.");
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var line = input.Lines[i];
            if (string.IsNullOrWhiteSpace(line.Description)) throw new BillingException($"Line {i + 1}: enter a description.");
            if (string.IsNullOrWhiteSpace(line.Unit)) throw new BillingException($"Line {i + 1}: choose a unit.");
            Validation.HsnSac(line.HsnSac);
        }
        var customer = Customers.Find(connection, input.CustomerId) ?? throw new BillingException("Choose a customer.");
        if (!customer.Active && previous?.Customer.Id != customer.Id) throw new BillingException($"{customer.Name} is inactive.");
        var company = CompanyStore.Read(connection);
        var place = input.PlaceOfSupply ?? customer.StateCode;
        Validation.RequireState(place);
        var supply = Gst.SupplyFor(company.StateCode, place);
        var totals = InvoiceCalculator.Calculate([.. input.Lines.Select(x => new LineInput(x.Quantity, x.Rate, x.GstRate, x.DiscountPercent))],
            new CalculationOptions(supply, input.Pricing, input.DiscountType, input.DiscountValue, input.RoundToRupee));
        return new Prepared(input, customer, company, place, supply, totals);
    }

    private static string TakeNumber(SqliteConnection connection, DateOnly date, string? requested)
    {
        var format = CompanyStore.ReadFormat(connection);
        var last = CompanyStore.LastUsed(connection, format, date);
        var number = string.IsNullOrWhiteSpace(requested) ? format.Format(date, last + 1) : requested.Trim();
        if (NumberFormat.Check(number) is { } problem) throw new BillingException(problem);
        if (connection.Scalar<long>("SELECT count(*) FROM invoices WHERE number = $number", ("$number", number)) > 0)
            throw new BillingException($"Invoice number {number} has already been used.");
        if (format.CounterOf(date, number) is { } counter && counter > last) CompanyStore.SaveLastUsed(connection, format.SeriesFor(date), counter);
        return number;
    }

    /// <summary>Column values for an invoice. Each parameter is named after its column.</summary>
    private static (string Name, object? Value)[] Values(Prepared x, string? number, InvoiceStatus status) =>
    [
        ("$number", number), ("$status", status), ("$work_type", x.Input.WorkType), ("$invoice_date", x.Input.Date), ("$due_date", x.Input.DueDate),
        ("$customer_id", x.Customer.Id), ("$customer_name", x.Customer.Name), ("$customer_gstin", x.Customer.Gstin), ("$customer_phone", x.Customer.Phone),
        ("$customer_address", x.Customer.Address), ("$customer_state", x.Customer.StateCode), ("$place_of_supply", x.Place),
        ("$po_number", x.Input.PoNumber.Trim()), ("$challan_number", x.Input.ChallanNumber.Trim()), ("$vehicle_number", x.Input.VehicleNumber.Trim()), ("$notes", x.Input.Notes.Trim()),
        ("$supply_type", x.Supply), ("$pricing_mode", x.Input.Pricing), ("$discount_type", x.Input.DiscountType),
        ("$discount_value", Money.ToScaled(x.Input.DiscountValue, 100, "Discount")), ("$round_to_rupee", x.Input.RoundToRupee),
        ("$subtotal", Money.ToPaise(x.Totals.Subtotal)), ("$line_discounts", Money.ToPaise(x.Totals.LineDiscounts)), ("$invoice_discount", Money.ToPaise(x.Totals.InvoiceDiscount)),
        ("$taxable", Money.ToPaise(x.Totals.Taxable)), ("$cgst", Money.ToPaise(x.Totals.Cgst)), ("$sgst", Money.ToPaise(x.Totals.Sgst)), ("$igst", Money.ToPaise(x.Totals.Igst)),
        ("$round_off", Money.ToPaise(x.Totals.RoundOff)), ("$grand_total", Money.ToPaise(x.Totals.GrandTotal)), ("$company_snapshot", JsonSerializer.Serialize(x.Company)),
    ];

    private static void SaveLines(SqliteConnection connection, long id, Prepared x)
    {
        static object? Size(decimal? value, string name) => value is { } size ? Money.ToScaled(size, 1000, name) : null;
        for (var i = 0; i < x.Input.Lines.Count; i++)
        {
            var (line, amounts) = (x.Input.Lines[i], x.Totals.Lines[i]);
            connection.Execute("""
                INSERT INTO invoice_lines (invoice_id, position, item_id, description, part_number, material, thickness, length, width, hsn_sac, unit,
                  quantity, rate_paise, gst_bp, discount_bp, gross, discount, discount_share, taxable, tax, total)
                VALUES ($invoice, $position, $item, $description, $part, $material, $thickness, $length, $width, $hsn, $unit,
                  $quantity, $rate, $gst, $discount_bp, $gross, $discount, $share, $taxable, $tax, $total)
                """, ("$invoice", id), ("$position", i + 1), ("$item", line.ItemId), ("$description", line.Stored), ("$part", line.PartNumber.Trim()),
                ("$material", line.Material.Trim()), ("$thickness", Size(line.Thickness, "Thickness")), ("$length", Size(line.Length, "Length")), ("$width", Size(line.Width, "Width")),
                ("$hsn", line.HsnSac.Trim()), ("$unit", line.Unit.Trim()), ("$quantity", Money.ToScaled(line.Quantity, 1000, "Quantity")), ("$rate", Money.ToPaise(line.Rate)),
                ("$gst", Money.ToScaled(line.GstRate, 100, "GST")), ("$discount_bp", Money.ToScaled(line.DiscountPercent, 100, "Discount")),
                ("$gross", Money.ToPaise(amounts.Gross)), ("$discount", Money.ToPaise(amounts.LineDiscount)), ("$share", Money.ToPaise(amounts.InvoiceDiscountShare)),
                ("$taxable", Money.ToPaise(amounts.Taxable)), ("$tax", Money.ToPaise(amounts.Tax)), ("$total", Money.ToPaise(amounts.Total)));
        }
    }

    private Invoice Load(SqliteConnection connection, long id)
    {
        var lines = connection.Query("SELECT * FROM invoice_lines WHERE invoice_id = $id ORDER BY position", x => (
            Line: Line(x),
            Amounts: new LineResult(x.Hundredths("gross"), x.Hundredths("discount"), x.Hundredths("discount_share"), x.Hundredths("taxable"), x.Hundredths("gst_bp"), x.Hundredths("tax"), x.Hundredths("total"))),
            ("$id", id));
        static InvoiceLine Line(SqliteDataReader x)
        {
            var (name, details) = InvoiceLine.Split(x.Text("description"));
            return new InvoiceLine(name, x.Text("unit"), x.Number("quantity") / 1000m, x.Hundredths("rate_paise"), x.Hundredths("gst_bp"), x.Hundredths("discount_bp"),
                x.Text("hsn_sac"), x.NumberOrNull("item_id"), x.Text("part_number"), x.Text("material"), x.Thousandths("thickness"), x.Thousandths("length"), x.Thousandths("width"), details);
        }
        return connection.Query($"SELECT i.*, {PaidSql} AS paid FROM invoices i WHERE i.id = $id", x =>
        {
            var supply = x.Choice<SupplyType>("supply_type");
            var amounts = lines.ConvertAll(line => line.Amounts);
            var cgst = x.Hundredths("cgst");
            return new Invoice(x.Number("id"), x.TextOrNull("number"), x.Choice<InvoiceStatus>("status"), (int)x.Number("revision"),
                new InvoiceInput(x.Number("customer_id"), x.Date("invoice_date"), x.Choice<WorkType>("work_type"), lines.ConvertAll(line => line.Line), x.Text("submission_token"),
                    x.Text("place_of_supply"), x.DateOrNull("due_date"), x.Choice<PricingMode>("pricing_mode"), x.Choice<DiscountType>("discount_type"), x.Hundredths("discount_value"),
                    x.Flag("round_to_rupee"), x.Text("po_number"), x.Text("challan_number"), x.Text("vehicle_number"), x.Text("notes")),
                new Customer(x.Text("customer_name"), x.Text("customer_gstin"), x.Text("customer_phone"), "", x.Text("customer_address"), x.Text("customer_state"), Id: x.Number("customer_id")),
                JsonSerializer.Deserialize<Company>(x.Text("company_snapshot"))!, supply,
                new InvoiceTotals(amounts, x.Hundredths("subtotal"), x.Hundredths("line_discounts"), x.Hundredths("invoice_discount"), x.Hundredths("taxable"), cgst,
                    x.Hundredths("sgst"), x.Hundredths("igst"), x.Hundredths("round_off"), x.Hundredths("grand_total"), InvoiceCalculator.Summarise(amounts, cgst, supply)),
                x.Hundredths("paid"), StateOf(x), x.TextOrNull("cancel_reason"));
        }, ("$id", id)).SingleOrDefault() ?? throw new BillingException("This invoice no longer exists.");
    }

    private PaymentState StateOf(SqliteDataReader x)
    {
        if (x.Choice<InvoiceStatus>("status") != InvoiceStatus.Issued) return PaymentState.None;
        var (total, paid) = (x.Number("grand_total"), x.Number("paid"));
        return paid >= total ? PaymentState.Paid : x.DateOrNull("due_date") < db.Today ? PaymentState.Overdue : paid > 0 ? PaymentState.PartPaid : PaymentState.Unpaid;
    }
}
