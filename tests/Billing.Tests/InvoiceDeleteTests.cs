using Billing.Core;
using Billing.Data;
using Xunit;

namespace Billing.Tests;

/// <summary>Deleting keeps the invoice numbers without gaps, takes the invoice's own PDF and nothing else, and leaves no trace but the audit log.</summary>
public sealed class InvoiceDeleteTests : IDisposable
{
    private readonly Workspace w = new();
    public void Dispose() => w.Dispose();

    private Invoice Issue() => w.Invoices.Issue(w.Admin, w.Input());
    private string Pdf(Invoice x) => InvoiceFiles.PdfFor(w.Db.Paths, x.Number!, x.Input.Date);

    private static void Write(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "%PDF-1.7 test");
    }

    [Fact]
    public void Only_drafts_and_the_newest_invoice_can_be_deleted()
    {
        var (first, second) = (Issue(), Issue());
        var draft = w.Invoices.SaveDraft(w.Admin, w.Input());
        Assert.Contains("Cancel", w.Invoices.WhyNotDelete(w.Admin, first.Id));
        Assert.Throws<BillingException>(() => w.Invoices.Delete(w.Admin, first.Id));
        Assert.Null(w.Invoices.WhyNotDelete(w.Admin, second.Id));
        Assert.Null(w.Invoices.WhyNotDelete(w.Admin, draft.Id));
        Assert.Equal([second.Number!], w.Invoices.Deletable(w.Admin));

        w.Invoices.Delete(w.Admin, draft.Id);
        w.Invoices.Delete(w.Admin, second.Id);
        Assert.Throws<BillingException>(() => w.Invoices.Get(w.Admin, second.Id));
        Assert.Equal([first.Number!], w.Invoices.Deletable(w.Admin)); // now the newest
        Assert.Equal(first.Id, Assert.Single(w.Invoices.Search(w.Admin, new InvoiceFilter())).Id);
    }

    [Fact]
    public void The_next_invoice_takes_the_deleted_number_again()
    {
        Issue();
        var newest = Issue();
        w.Invoices.Delete(w.Admin, newest.Id);
        var (format, next) = new CompanyStore(w.Db).Numbering();
        Assert.Equal(newest.Number, format.Format(w.Db.Today, next));
        Assert.Equal(newest.Number, Issue().Number);
    }

    [Fact]
    public void Its_payments_go_with_it_and_the_audit_log_keeps_a_record()
    {
        var x = Issue();
        w.Invoices.RecordPayment(w.Admin, x.Id, w.Db.Today, 500, PaymentMethod.Cash, "", Guid.NewGuid().ToString());
        w.Invoices.Delete(w.Admin, x.Id);
        Assert.Equal(0m, new Insights(w.Db).Period(w.Admin, Span.For(PeriodKind.Today, w.Db.Today)).Now.Received);
        using var connection = w.Db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT count(*) FROM payments) || ' ' || (SELECT count(*) FROM invoice_lines) || ' ' || (SELECT count(*) FROM audit_log WHERE action = 'invoice deleted')";
        Assert.Equal("0 0 1", command.ExecuteScalar());
    }

    [Fact]
    public void A_newest_cancelled_invoice_can_be_deleted_but_not_by_a_billing_user()
    {
        var x = w.Invoices.Cancel(w.Admin, Issue().Id, "made twice");
        var billing = w.SignInAs(Role.Billing);
        Assert.NotNull(w.Invoices.WhyNotDelete(billing, x.Id));
        Assert.Throws<BillingException>(() => w.Invoices.Delete(billing, x.Id));
        Assert.Null(w.Invoices.WhyNotDelete(w.Admin, x.Id));
        w.Invoices.Delete(w.Admin, x.Id);
    }

    [Fact]
    public void Only_the_invoices_own_PDF_is_removed()
    {
        var (kept, gone) = (Issue(), Issue());
        Write(Pdf(kept));
        Write(Pdf(gone));
        Write(Pdf(gone) + ".part");
        var neighbour = Path.Combine(Path.GetDirectoryName(Pdf(gone))!, "notes.pdf");
        Write(neighbour);

        w.Invoices.Delete(w.Admin, gone.Id);
        Assert.Equal(Path.GetFullPath(Pdf(gone)), InvoiceFiles.RemovePdf(w.Db.Paths, gone.Number!, gone.Input.Date));
        Assert.False(File.Exists(Pdf(gone)));
        Assert.False(File.Exists(Pdf(gone) + ".part"));
        Assert.True(File.Exists(Pdf(kept)));
        Assert.True(File.Exists(neighbour));
        Assert.Null(InvoiceFiles.RemovePdf(w.Db.Paths, gone.Number!, gone.Input.Date)); // already gone: no error
    }

    [Fact]
    public void A_number_that_reaches_outside_the_invoices_folder_is_refused()
    {
        var outside = Path.Combine(w.Root, "outside.pdf");
        Write(outside);
        Assert.Throws<BillingException>(() => InvoiceFiles.RemovePdf(w.Db.Paths, @"..\..\..\outside", w.Db.Today));
        Assert.True(File.Exists(outside));
    }

    /// <summary>Puts the database back to format 1, as the user's own database was before this version.</summary>
    private void MakeFormatOne()
    {
        using var connection = w.Db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            ALTER TABLE users DROP COLUMN deleted_at; DROP TABLE recovery_requests; DROP TABLE otp_codes; DROP TABLE otp_flows;
            ALTER TABLE users DROP COLUMN email; ALTER TABLE users DROP COLUMN mobile; ALTER TABLE users DROP COLUMN email_verified_at;
            ALTER TABLE users DROP COLUMN mobile_verified_at; ALTER TABLE users DROP COLUMN awaiting_verification;
            DROP TRIGGER invoices_keep_issued; DROP TABLE invoice_delete_permit;
            CREATE TRIGGER invoices_keep_issued BEFORE DELETE ON invoices WHEN old.status <> 'Draft'
            BEGIN SELECT RAISE(ABORT, 'Issued invoices cannot be deleted.'); END;
            PRAGMA user_version = 1;
            """;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void An_older_database_is_backed_up_and_then_upgraded_once()
    {
        var x = Issue();
        MakeFormatOne();
        Assert.True(w.Db.NeedsUpgrade);
        var before = w.Backups.UpgradeIfNeeded()!;
        Assert.Equal((BackupKind.BeforeUpgrade, 1), (before.Info.Kind, before.Info.SchemaVersion));
        Assert.False(w.Db.NeedsUpgrade);
        Assert.Null(w.Backups.UpgradeIfNeeded());
        Assert.Equal(x.Number, w.Invoices.Get(w.Admin, x.Id).Number); // nothing else changed
        w.Invoices.Delete(w.Admin, x.Id);

        // The backup still holds format 1, and is upgraded as it is restored.
        w.Backups.Restore(before.Path, w.Admin);
        Assert.False(w.Db.NeedsUpgrade);
        Assert.Equal(x.Number, w.Invoices.Get(w.Admin, x.Id).Number);
        Assert.Equal(1, Backups.ReadInfo(before.Path).SchemaVersion);
    }

    [Fact]
    public void Without_a_permit_the_database_still_refuses_to_delete_an_issued_invoice()
    {
        var x = Issue();
        using var connection = w.Db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"DELETE FROM invoices WHERE id = {x.Id}";
        Assert.Contains("cannot be deleted", Assert.ThrowsAny<Exception>(() => command.ExecuteNonQuery()).Message);
    }

    [Fact]
    public void An_item_description_is_kept_apart_from_its_name()
    {
        var input = w.Input() with { Lines = [new InvoiceLine("Laser welding", "piece", 2, 450, 18, Details: "Stainless brackets, both sides")] };
        var x = w.Invoices.Get(w.Admin, w.Invoices.Issue(w.Admin, input).Id);
        Assert.Equal(("Laser welding", "Stainless brackets, both sides"), (x.Input.Lines[0].Description, x.Input.Lines[0].Details));
        Assert.Equal("Laser welding", Assert.Single(new Insights(w.Db).Period(w.Admin, Span.For(PeriodKind.Today, w.Db.Today)).Work).Name);
        Assert.Equal("", w.Invoices.Get(w.Admin, Issue().Id).Input.Lines[0].Details); // a line without one
    }

    [Fact]
    public void A_saved_price_is_not_changed_by_billing_at_another_price()
    {
        var item = new Catalogue(w.Db).Save(w.Admin, new Item("Powder coating", ItemKind.Service, "sq ft", 35, 18, "998873", Notes: "RAL 7035"));
        var input = w.Input() with { Lines = [new InvoiceLine(item.Name, item.Unit, 10, 32, item.GstRate, ItemId: item.Id, Details: item.Notes)] };
        var x = w.Invoices.Issue(w.Admin, input);
        Assert.Equal(32m, x.Input.Lines[0].Rate);
        Assert.Equal(35m, new Catalogue(w.Db).Search(w.Admin, "RAL").Single().Rate); // found by its description too
    }
}
