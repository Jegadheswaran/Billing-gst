using System.Text.Json;
using Billing.Core;

namespace Billing.Tests;

public class CalculatorTests
{
    private static InvoiceTotals Run(CalculationOptions options, params (decimal Qty, decimal Rate, decimal Gst, decimal Disc)[] lines) =>
        InvoiceCalculator.Calculate([.. lines.Select(x => new LineInput(x.Qty, x.Rate, x.Gst, x.Disc))], options);

    [Theory]
    [InlineData(DiscountType.Percent, 10, 180, 32.40, 212.40)]
    [InlineData(DiscountType.Amount, 25, 175, 31.50, 206.50)]
    public void Discount_comes_off_before_gst(DiscountType type, decimal value, decimal taxable, decimal tax, decimal total)
    {
        var t = Run(new(DiscountType: type, DiscountValue: value), (2, 100, 18, 0));
        Assert.Equal((taxable, tax, total), (t.Taxable, t.Tax, t.GrandTotal));
    }

    [Fact]
    public void Mixed_rates_share_the_discount()
    {
        var t = Run(new(DiscountValue: 10), (1, 100, 5, 0), (1, 200, 18, 0));
        Assert.Equal((270m, 36.90m, 306.90m), (t.Taxable, t.Tax, t.GrandTotal));
        Assert.Equal([(5m, 90m, 4.50m), (18m, 180m, 32.40m)], t.TaxSummary.Select(x => (x.Rate, x.Taxable, x.Tax)));
    }

    [Fact]
    public void Included_gst_is_taken_out_of_the_price()
    {
        var t = Run(new(Pricing: PricingMode.GstIncluded), (1, 118, 18, 0));
        Assert.Equal((100m, 9m, 9m, 118m), (t.Taxable, t.Cgst, t.Sgst, t.GrandTotal));
    }

    [Fact]
    public void Interstate_tax_is_igst_only()
    {
        var t = Run(new(SupplyType.InterState), (1, 1000, 18, 0));
        Assert.Equal((0m, 0m, 180m), (t.Cgst, t.Sgst, t.Igst));
        Assert.Equal(180m, Assert.Single(t.TaxSummary).Igst);
    }

    [Fact]
    public void Rounds_half_a_paisa_up_where_the_old_program_did_not()
    {
        Assert.Equal(4.02m, Run(new(), (1, 80.30m, 5, 0)).Tax);
        Assert.Equal(5.45m, Run(new(), (0.15m, 36.30m, 0, 0)).Subtotal);
    }

    [Fact]
    public void A_free_last_line_does_not_lose_the_discount() =>
        Assert.Equal(190m, Run(new(DiscountType: DiscountType.Amount, DiscountValue: 10), (1, 200, 18, 0), (1, 0, 18, 0)).Taxable);

    [Fact]
    public void Round_off_is_shown_separately()
    {
        var t = Run(new(RoundToRupee: true), (1, 99.99m, 18, 0));
        Assert.Equal((0.01m, 118m), (t.RoundOff, t.GrandTotal));
    }

    [Fact]
    public void Wrong_input_is_refused()
    {
        Assert.Throws<BillingException>(() => Run(new(), (0, 10, 18, 0)));
        Assert.Throws<BillingException>(() => Run(new(), (1, -1, 18, 0)));
        Assert.Throws<BillingException>(() => Run(new(), (1, 10, 101, 0)));
        Assert.Throws<BillingException>(() => Run(new(DiscountValue: 101), (1, 10, 18, 0)));
        Assert.Throws<BillingException>(() => Run(new(DiscountType: DiscountType.Amount, DiscountValue: 11), (1, 10, 18, 0)));
    }

    private sealed record Case(decimal[][] I, JsonElement[] O, decimal[] T, decimal[][] L);

    [Fact]
    public void Matches_4000_reference_invoices_and_always_adds_up()
    {
        var cases = JsonSerializer.Deserialize<Case[]>(File.ReadAllText("fixtures/calculation-cases.json"), JsonSerializerOptions.Web)!;
        Assert.Equal(4000, cases.Length);
        var problems = new List<string>();
        foreach (var (c, n) in cases.Select((c, n) => (c, n)))
        {
            var options = new CalculationOptions(
                c.O[0].GetString() == "inter" ? SupplyType.InterState : SupplyType.IntraState,
                c.O[1].GetString() == "inclusive" ? PricingMode.GstIncluded : PricingMode.GstExtra,
                c.O[2].GetString() == "amount" ? DiscountType.Amount : DiscountType.Percent, c.O[3].GetDecimal(), c.O[4].GetInt32() == 1);
            var t = InvoiceCalculator.Calculate([.. c.I.Select(x => new LineInput(x[0], x[1], x[2], x[3]))], options);

            Assert.Equal(t.Taxable + t.Tax + t.RoundOff, t.GrandTotal);
            Assert.Equal(t.InvoiceDiscount, t.Lines.Sum(x => x.InvoiceDiscountShare));
            Assert.Equal((t.Taxable, t.Cgst, t.Sgst, t.Igst),
                (t.TaxSummary.Sum(x => x.Taxable), t.TaxSummary.Sum(x => x.Cgst), t.TaxSummary.Sum(x => x.Sgst), t.TaxSummary.Sum(x => x.Igst)));
            Assert.All(t.TaxSummary, x => Assert.True(Math.Abs(x.Cgst - x.Sgst) <= 0.01m));

            decimal[] actual = [t.Subtotal, t.LineDiscounts, t.InvoiceDiscount, t.Taxable, t.Cgst, t.Sgst, t.Igst, t.RoundOff, t.GrandTotal];
            if (!actual.SequenceEqual(c.T) || !t.Lines.SelectMany(x => new[] { x.Taxable, x.Tax }).SequenceEqual(c.L.SelectMany(x => x)))
                problems.Add($"case {n}: expected {string.Join(' ', c.T)} but got {string.Join(' ', actual)}");
        }
        Assert.True(problems.Count == 0, $"{problems.Count} differ\n" + string.Join('\n', problems.Take(5)));
    }
}

public class NumberAndWordTests
{
    private static readonly DateOnly March = new(2027, 3, 31), April = new(2027, 4, 1);

    [Fact]
    public void Financial_year_changes_on_1_April()
    {
        var format = new NumberFormat("SI", true, 4);
        Assert.Equal("SI/26-27/0042", format.Format(March, 42));
        Assert.Equal("SI/27-28/0001", format.Format(April, 1));
        Assert.Equal("INV-07", new NumberFormat("INV", false).Format(March, 7));
        Assert.Equal("07", new NumberFormat("", false).Format(March, 7));
    }

    [Fact]
    public void Counter_is_read_only_from_its_own_series()
    {
        var format = new NumberFormat("SI", true);
        Assert.Equal(42, format.CounterOf(March, "si/26-27/0042"));
        Assert.Null(format.CounterOf(April, "SI/26-27/0042"));
        Assert.Null(format.CounterOf(March, "SI/26-27/42A"));
        Assert.Null(new NumberFormat("SI", false).CounterOf(March, "SI/26-27/0042"));
    }

    [Fact]
    public void Numbers_follow_gst_rules()
    {
        Assert.Null(InvoiceNumberCheck("SI/26-27/0042"));
        Assert.NotNull(InvoiceNumberCheck("EXAMPLE/26-27/1"));
        Assert.NotNull(InvoiceNumberCheck("SI 42"));
        Assert.NotNull(InvoiceNumberCheck(""));
        Assert.Throws<BillingException>(() => new NumberFormat("EXAMPLETRADERS", true).Format(March, 1));
        static string? InvoiceNumberCheck(string x) => NumberFormat.Check(x);
    }

    [Theory]
    [InlineData(0, "Rupees Zero Only")]
    [InlineData(0.05, "Five Paise Only")]
    [InlineData(100.50, "Rupees One Hundred and Fifty Paise Only")]
    [InlineData(118, "Rupees One Hundred Eighteen Only")]
    [InlineData(105000, "Rupees One Lakh Five Thousand Only")]
    [InlineData(12345678.90, "Rupees One Crore Twenty Three Lakh Forty Five Thousand Six Hundred Seventy Eight and Ninety Paise Only")]
    [InlineData(1000000000, "Rupees One Hundred Crore Only")]
    public void Amounts_in_words(decimal amount, string expected) => Assert.Equal(expected, AmountInWords.Rupees(amount));

    [Fact]
    public void Gstin_check()
    {
        Assert.Null(Gst.CheckGstin("33ABCDE1234F1Z7"));
        Assert.Null(Gst.CheckGstin(" 33abcde1234f1z7 "));
        Assert.Contains("typing mistake", Gst.CheckGstin("33ABCDE1243F1Z7"));
        Assert.Contains("state code", Gst.CheckGstin("99AFTFS8854A1ZM"));
        Assert.Contains("15", Gst.CheckGstin("33ABCDE"));
        Assert.True(Gst.IsHsnOrSac("998873") && Gst.IsHsnOrSac("7308") && Gst.IsHsnOrSac("73089090"));
        Assert.False(Gst.IsHsnOrSac("730") || Gst.IsHsnOrSac("73089") || Gst.IsHsnOrSac("ABCD"));
    }

    [Fact]
    public void Sheet_quantities()
    {
        Assert.Equal(58.875m, SheetMetal.WeightKg(2500, 1500, 2, 7.85m));
        Assert.Equal(40.365m, SheetMetal.SquareFeet(2500, 1500));
    }

    [Fact]
    public void Money_refuses_lost_precision()
    {
        Assert.Equal(1005, Money.ToPaise(10.05m));
        Assert.Throws<BillingException>(() => Money.ToPaise(10.055m));
    }
}

public class AccessTests
{
    [Fact]
    public void Password_hash_round_trip()
    {
        var hash = Passwords.Hash("steel sheet 42");
        Assert.True(Passwords.Verify("steel sheet 42", hash));
        Assert.False(Passwords.Verify("Steel sheet 42", hash));
        Assert.NotEqual(hash, Passwords.Hash("steel sheet 42"));
        Assert.DoesNotContain("steel", hash);
        Assert.NotNull(Passwords.Check("short"));
    }

    [Fact]
    public void Recovery_codes_are_long_and_different()
    {
        var code = Passwords.NewRecoveryCode();
        Assert.Matches("^([A-HJ-NP-Z2-9]{4}-){4}[A-HJ-NP-Z2-9]{4}$", code);
        Assert.NotEqual(code, Passwords.NewRecoveryCode());
    }

    [Fact]
    public void Only_administrators_cancel_and_administer()
    {
        Assert.All(Enum.GetValues<Permission>(), x => Assert.True(Role.Administrator.Allows(x)));
        Assert.True(Role.Billing.Allows(Permission.EditInvoices));
        Assert.False(Role.Billing.Allows(Permission.CancelInvoices) || Role.Billing.Allows(Permission.ViewReports) || Role.Billing.Allows(Permission.Administer));
        Assert.Equal([Permission.ViewRecords], Enum.GetValues<Permission>().Where(x => Role.ViewOnly.Allows(x)));
    }
}
