using Billing.Core;
using Billing.Data;
using Microsoft.Data.Sqlite;

namespace Billing.Tests;

public class InvoiceTests : IDisposable
{
    private readonly Workspace w = new();
    public void Dispose() => w.Dispose();

    [Fact]
    public void Invoice_date_never_moves_even_just_after_midnight()
    {
        Assert.Equal(new DateOnly(2026, 12, 1), w.Db.Today);
        var invoice = w.Invoices.Issue(w.Admin, w.Input());
        for (var i = 0; i < 5; i++) invoice = w.Invoices.Update(w.Admin, invoice.Id, invoice.Revision, invoice.Input);
        Assert.Equal(new DateOnly(2026, 12, 1), w.Invoices.Get(w.Admin, invoice.Id).Input.Date);
        Assert.Single(w.Invoices.Search(w.Admin, new InvoiceFilter(From: new(2026, 12, 1), To: new(2026, 12, 1))));
    }

    [Fact]
    public void Everything_entered_is_stored_and_read_back()
    {
        var input = w.Input() with
        {
            WorkType = WorkType.Supply, DueDate = new(2026, 12, 31), PlaceOfSupply = "33", PoNumber = "PO-7", ChallanNumber = "DC-9", VehicleNumber = "TN39 AB 1234", Notes = "Urgent",
            Pricing = PricingMode.GstIncluded, DiscountType = DiscountType.Amount, DiscountValue = 12.50m, RoundToRupee = false,
            Lines =
            [
                new InvoiceLine("Bracket", "kg", 12.345m, 98.75m, 18, 2.5m, "7308", null, "SK-101", "MS", 2.5m, 1250.125m, 600),
                new InvoiceLine("Bracket", "kg", 1, 50, 12),
            ],
        };
        var saved = w.Invoices.Get(w.Admin, w.Invoices.Issue(w.Admin, input).Id);
        Assert.Equal(input.Lines, saved.Input.Lines);
        Assert.Equal(input, saved.Input with { Lines = input.Lines });

        var expected = InvoiceCalculator.Calculate([.. input.Lines.Select(x => new LineInput(x.Quantity, x.Rate, x.GstRate, x.DiscountPercent))],
            new CalculationOptions(SupplyType.IntraState, input.Pricing, input.DiscountType, input.DiscountValue, false));
        Assert.Equal(expected.Lines, saved.Totals.Lines);
        Assert.Equal(expected.TaxSummary, saved.Totals.TaxSummary);
        Assert.Equal(expected, saved.Totals with { Lines = expected.Lines, TaxSummary = expected.TaxSummary });
    }

    [Fact]
    public void Numbers_run_in_order_and_are_never_reused()
    {
        new CompanyStore(w.Db).SetNumbering(w.Admin, new NumberFormat("SI", true, 4), 1);
        Assert.Equal("SI/26-27/0001", w.Invoices.Issue(w.Admin, w.Input()).Number);
        var second = w.Invoices.Issue(w.Admin, w.Input());
        w.Invoices.Cancel(w.Admin, second.Id, "Wrong customer");
        Assert.Equal("SI/26-27/0003", w.Invoices.Issue(w.Admin, w.Input()).Number);
        Assert.Equal("SI/26-27/0050", w.Invoices.Issue(w.Admin, w.Input(), "SI/26-27/0050").Number);
        Assert.Equal("SI/26-27/0051", w.Invoices.Issue(w.Admin, w.Input()).Number);
        Assert.Equal("SI/27-28/0001", w.Invoices.Issue(w.Admin, w.Input(date: new(2027, 4, 1))).Number);
        Assert.Throws<BillingException>(() => w.Invoices.Issue(w.Admin, w.Input(), "si/26-27/0002"));
        Assert.Throws<BillingException>(() => w.Invoices.Issue(w.Admin, w.Input(), "TOO LONG A NUMBER"));
    }

    [Fact]
    public void Numbering_can_continue_from_earlier_bills()
    {
        var store = new CompanyStore(w.Db);
        store.SetNumbering(w.Admin, new NumberFormat("abc", true, 3), 118);
        Assert.Equal("ABC/26-27/118", w.Invoices.Issue(w.Admin, w.Input()).Number);
        Assert.Equal(119, store.Numbering().Next);
        Assert.Throws<BillingException>(() => store.SetNumbering(w.Admin, new NumberFormat("ABC", true, 3), 118));
        Assert.Throws<BillingException>(() => store.SetNumbering(w.Admin, new NumberFormat("EXAMPLETRADERS", true), 1));
        store.SetNumbering(w.Admin, new NumberFormat("", false), 1);
        Assert.Equal("01", w.Invoices.Issue(w.Admin, w.Input()).Number);
    }

    [Fact]
    public void Saving_twice_creates_one_invoice()
    {
        var input = w.Input();
        Assert.Equal(w.Invoices.Issue(w.Admin, input).Id, w.Invoices.Issue(w.Admin, input).Id);
        Assert.Single(w.Invoices.Search(w.Admin, new InvoiceFilter()));
    }

    [Fact]
    public void A_failed_save_leaves_nothing_behind_and_no_gap()
    {
        var bad = w.Input() with { Lines = [new InvoiceLine("Good", "piece", 1, 10, 18), new InvoiceLine("Too precise", "piece", 1.00001m, 10, 18)] };
        Assert.Throws<BillingException>(() => w.Invoices.Issue(w.Admin, bad));
        Assert.Empty(w.Invoices.Search(w.Admin, new InvoiceFilter()));
        Assert.Equal("INV-01", w.Invoices.Issue(w.Admin, w.Input()).Number);
    }

    [Fact]
    public void Drafts_have_no_number_until_issued()
    {
        var draft = w.Invoices.SaveDraft(w.Admin, w.Input());
        Assert.Equal((null, InvoiceStatus.Draft), (draft.Number, draft.Status));
        var abandoned = w.Invoices.SaveDraft(w.Admin, w.Input());
        abandoned = w.Invoices.Update(w.Admin, abandoned.Id, abandoned.Revision, abandoned.Input);
        w.Invoices.DiscardDraft(w.Admin, abandoned.Id);
        var issued = w.Invoices.Update(w.Admin, draft.Id, draft.Revision, draft.Input, issue: true);
        Assert.Equal(("INV-01", InvoiceStatus.Issued), (issued.Number, issued.Status));
        Assert.Throws<BillingException>(() => w.Invoices.DiscardDraft(w.Admin, issued.Id));
    }

    [Fact]
    public void Two_edits_at_once_do_not_overwrite_each_other()
    {
        var invoice = w.Invoices.Issue(w.Admin, w.Input());
        w.Invoices.Update(w.Admin, invoice.Id, invoice.Revision, w.Input(2000));
        Assert.Throws<BillingException>(() => w.Invoices.Update(w.Admin, invoice.Id, invoice.Revision, w.Input(3000)));
        Assert.Equal(2360, w.Invoices.Get(w.Admin, invoice.Id).Totals.GrandTotal);
    }

    [Fact]
    public void Edits_keep_the_number_the_year_and_the_earlier_version()
    {
        var invoice = w.Invoices.Issue(w.Admin, w.Input());
        Assert.Throws<BillingException>(() => w.Invoices.Update(w.Admin, invoice.Id, invoice.Revision, w.Input(date: new(2027, 4, 1))));
        Assert.Equal(invoice.Number, w.Invoices.Update(w.Admin, invoice.Id, invoice.Revision, w.Input(2000)).Number);
        using var connection = w.Db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT snapshot FROM invoice_history";
        Assert.Contains("\"GrandTotal\":1180", (string)command.ExecuteScalar()!);
    }

    [Fact]
    public void Supply_type_follows_place_of_supply()
    {
        Assert.Equal(90, w.Invoices.Issue(w.Admin, w.Input()).Totals.Cgst);
        var kerala = w.Invoices.Issue(w.Admin, w.Input() with { PlaceOfSupply = "32" });
        Assert.Equal((SupplyType.InterState, 0m, 180m), (kerala.Supply, kerala.Totals.Cgst, kerala.Totals.Igst));
    }

    [Fact]
    public void Old_invoices_keep_the_customer_and_company_as_they_were()
    {
        var invoice = w.Invoices.Issue(w.Admin, w.Input());
        new Customers(w.Db).Save(w.Admin, w.Customer with { Name = "Renamed" });
        new CompanyStore(w.Db).Save(w.Admin, new Company("Renamed company"));
        var saved = w.Invoices.Get(w.Admin, invoice.Id);
        Assert.Equal(("Test Engineering", "Example Traders"), (saved.Customer.Name, saved.Company.Name));
    }

    [Fact]
    public void Payments_decide_the_status()
    {
        var invoice = w.Invoices.Issue(w.Admin, w.Input() with { DueDate = new(2026, 12, 10) });
        Assert.Equal(PaymentState.Unpaid, invoice.PaymentState);
        Invoice Pay(decimal amount, string token, int daysLater = 0) =>
            w.Invoices.RecordPayment(w.Admin, invoice.Id, w.Db.Today.AddDays(daysLater), amount, PaymentMethod.Upi, "ref", token);

        Pay(500, "t1");
        invoice = Pay(500, "t1");
        Assert.Equal((PaymentState.PartPaid, 680m), (invoice.PaymentState, invoice.Balance));
        Assert.Throws<BillingException>(() => Pay(680.01m, "t2"));
        Assert.Throws<BillingException>(() => Pay(1, "t3", daysLater: 1));
        Assert.Throws<BillingException>(() => w.Invoices.Cancel(w.Admin, invoice.Id, "x"));
        Assert.Throws<BillingException>(() => w.Invoices.Update(w.Admin, invoice.Id, invoice.Revision, w.Input(100)));

        w.Clock.Now = w.Clock.Now.AddDays(10);
        Assert.Equal(PaymentState.Overdue, w.Invoices.Get(w.Admin, invoice.Id).PaymentState);
        Assert.Equal(PaymentState.Paid, Pay(680, "t4").PaymentState);

        foreach (var payment in w.Invoices.Payments(w.Admin, invoice.Id)) w.Invoices.VoidPayment(w.Admin, payment.Id, "Entered twice");
        Assert.Equal((2, 1180m), (w.Invoices.Payments(w.Admin, invoice.Id).Count(x => x.Voided), w.Invoices.Get(w.Admin, invoice.Id).Balance));
        Assert.Equal(InvoiceStatus.Cancelled, w.Invoices.Cancel(w.Admin, invoice.Id, "Order withdrawn").Status);
    }

    [Theory]
    [InlineData("DELETE FROM invoices")]
    [InlineData("UPDATE invoices SET number = 'X'")]
    [InlineData("UPDATE invoices SET grand_total = 1")]
    [InlineData("DELETE FROM audit_log")]
    [InlineData("UPDATE audit_log SET action = ''")]
    public void The_database_itself_protects_issued_invoices(string sql)
    {
        w.Invoices.Issue(w.Admin, w.Input());
        using var connection = w.Db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
    }

    [Fact]
    public void Search_filters()
    {
        w.Invoices.Issue(w.Admin, w.Input(100, new(2026, 11, 1)) with { PoNumber = "PO_5%" });
        w.Invoices.Issue(w.Admin, w.Input(1000));
        w.Invoices.SaveDraft(w.Admin, w.Input(5000));
        int Count(InvoiceFilter filter) => w.Invoices.Search(w.Admin, filter).Count;
        Assert.Equal(3, Count(new()));
        Assert.Equal(1, Count(new(Text: "v-02")));
        Assert.Equal(1, Count(new(Text: "po_5%")));
        Assert.Equal(0, Count(new(Text: "100%")));
        Assert.Equal(3, Count(new(Text: "engineering")));
        Assert.Equal(2, Count(new(Status: InvoiceStatus.Issued)));
        Assert.Equal(1, Count(new(Minimum: 2000)));
        Assert.Equal(2, Count(new(From: new(2026, 12, 1))));
        Assert.Equal(1, Count(new(Limit: 1)));
        Assert.Equal(118, w.Invoices.Search(w.Admin, new(OldestFirst: true))[0].Total);
    }

    [Fact]
    public void Roles_are_enforced_below_the_screens()
    {
        var invoice = w.Invoices.Issue(w.Admin, w.Input());
        var (viewer, biller) = (w.SignInAs(Role.ViewOnly), w.SignInAs(Role.Billing));
        Assert.Equal(invoice.Number, w.Invoices.Get(viewer, invoice.Id).Number);
        Assert.Throws<PermissionException>(() => w.Invoices.Issue(viewer, w.Input()));
        Assert.Throws<PermissionException>(() => new Customers(w.Db).Save(viewer, new Customer("X")));
        Assert.NotNull(w.Invoices.Issue(biller, w.Input()).Number);
        Assert.Throws<PermissionException>(() => w.Invoices.Cancel(biller, invoice.Id, "x"));
        Assert.Throws<PermissionException>(() => w.Users.List(biller));
        Assert.Throws<PermissionException>(() => w.Backups.Create(biller));
        Assert.Throws<PermissionException>(() => new CompanyStore(w.Db).Save(biller, new Company("X")));
    }

    [Fact]
    public void Customers_are_checked()
    {
        var customers = new Customers(w.Db);
        var saved = customers.Save(w.Admin, new Customer("With GST", Gstin: "33abcde1234f1z7", Phone: "0421-2234567"));
        Assert.Equal("33ABCDE1234F1Z7", saved.Gstin);
        Assert.Throws<BillingException>(() => customers.Save(w.Admin, new Customer("Same GST", Gstin: "33ABCDE1234F1Z7")));
        Assert.Throws<BillingException>(() => customers.Save(w.Admin, new Customer("Wrong state", Gstin: "33ABCDE1234F1Z7", StateCode: "32")));
        Assert.Throws<BillingException>(() => customers.Save(w.Admin, new Customer("Bad phone", Phone: "12")));
        Assert.Equal("", customers.Save(w.Admin, saved with { Phone = "", Gstin = "" }).Phone);
        w.Invoices.Issue(w.Admin, w.Input());
        Assert.Throws<BillingException>(() => customers.Delete(w.Admin, w.Customer.Id));
        customers.Delete(w.Admin, saved.Id);
        Assert.Single(customers.Search(w.Admin, includeInactive: true));
    }

    [Fact]
    public void Deleting_an_item_does_not_change_old_invoices()
    {
        var catalogue = new Catalogue(w.Db);
        var category = catalogue.SaveCategory(w.Admin, new Category("Cutting"));
        var item = catalogue.Save(w.Admin, new Item("Laser cutting", ItemKind.Service, "metre", 45.50m, 18, "998873", category.Id));
        Assert.Throws<BillingException>(() => catalogue.Save(w.Admin, new Item("LASER cutting", ItemKind.Service, "kg", 1, 18)));
        Assert.Equal(item, Assert.Single(catalogue.Search(w.Admin, "9988", category.Id)));
        var invoice = w.Invoices.Issue(w.Admin, w.Input() with { Lines = [new InvoiceLine("Laser cutting", "metre", 10, 45.50m, 18, ItemId: item.Id)] });
        catalogue.Delete(w.Admin, item.Id);
        catalogue.DeleteCategory(w.Admin, category.Id);
        var line = w.Invoices.Get(w.Admin, invoice.Id).Input.Lines[0];
        Assert.Equal(("Laser cutting", 45.50m, null), (line.Description, line.Rate, line.ItemId));
    }
}
