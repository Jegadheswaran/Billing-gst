namespace Billing.Core;

public enum SupplyType { IntraState, InterState }
public enum PricingMode { GstExtra, GstIncluded }
public enum DiscountType { Percent, Amount }

public sealed record LineInput(decimal Quantity, decimal Rate, decimal GstRate, decimal DiscountPercent = 0);

public sealed record CalculationOptions(
    SupplyType Supply = SupplyType.IntraState,
    PricingMode Pricing = PricingMode.GstExtra,
    DiscountType DiscountType = DiscountType.Percent,
    decimal DiscountValue = 0,
    bool RoundToRupee = false);

public sealed record LineResult(
    decimal Gross, decimal LineDiscount, decimal InvoiceDiscountShare, decimal Taxable, decimal GstRate, decimal Tax, decimal Total);

public sealed record TaxSummaryRow(decimal Rate, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst)
{
    public decimal Tax => Cgst + Sgst + Igst;
}

public sealed record InvoiceTotals(
    IReadOnlyList<LineResult> Lines, decimal Subtotal, decimal LineDiscounts, decimal InvoiceDiscount, decimal Taxable,
    decimal Cgst, decimal Sgst, decimal Igst, decimal RoundOff, decimal GrandTotal, IReadOnlyList<TaxSummaryRow> TaxSummary)
{
    public decimal Tax => Cgst + Sgst + Igst;
    public decimal TotalDiscount => LineDiscounts + InvoiceDiscount;
}

/// <summary>The only place in the application where invoice amounts are worked out.</summary>
public static class InvoiceCalculator
{
    public static InvoiceTotals Calculate(IReadOnlyList<LineInput> lines, CalculationOptions options)
    {
        var first = lines.Select((line, i) => FirstPass(line, i, options.Pricing)).ToArray();
        var taxableBefore = first.Sum(x => x.TaxableBefore);

        if (options.DiscountValue < 0) throw new BillingException("The discount cannot be negative.");
        if (options.DiscountType == DiscountType.Percent && options.DiscountValue > 100)
            throw new BillingException("The discount cannot be more than 100%.");
        if (options.DiscountType == DiscountType.Amount && options.DiscountValue > taxableBefore)
            throw new BillingException($"The discount cannot be more than the taxable value of ₹{taxableBefore:0.00}.");

        var invoiceDiscount = Money.Round(options.DiscountType == DiscountType.Amount
            ? options.DiscountValue
            : taxableBefore * options.DiscountValue / 100);

        var results = ShareDiscount(first, taxableBefore, invoiceDiscount);
        var taxable = results.Sum(x => x.Taxable);
        var tax = results.Sum(x => x.Tax);
        var (cgst, sgst, igst) = Split(tax, options.Supply);
        var exact = taxable + tax;
        var roundOff = options.RoundToRupee ? Money.RoundToRupee(exact) - exact : 0;

        return new InvoiceTotals(results, first.Sum(x => x.Gross), first.Sum(x => x.Discount), invoiceDiscount, taxable,
            cgst, sgst, igst, roundOff, exact + roundOff, Summarise(results, cgst, options.Supply));
    }

    private static (decimal Gross, decimal Discount, decimal TaxableBefore, decimal GstRate) FirstPass(LineInput line, int index, PricingMode pricing)
    {
        var name = $"Line {index + 1}";
        if (line.Quantity <= 0) throw new BillingException($"{name}: the quantity must be more than zero.");
        if (line.Rate < 0) throw new BillingException($"{name}: the rate cannot be negative.");
        if (line.GstRate is < 0 or > 100) throw new BillingException($"{name}: GST must be between 0% and 100%.");
        if (line.DiscountPercent is < 0 or > 100) throw new BillingException($"{name}: the discount must be between 0% and 100%.");

        var gross = Money.Round(line.Quantity * line.Rate);
        var discount = Money.Round(gross * line.DiscountPercent / 100);
        var after = gross - discount;
        var taxable = pricing == PricingMode.GstIncluded ? Money.Round(after * 100 / (100 + line.GstRate)) : after;
        return (gross, discount, taxable, line.GstRate);
    }

    /// <summary>Shares the invoice discount in proportion to value. The last line with a value takes the remaining paise.</summary>
    private static LineResult[] ShareDiscount(
        (decimal Gross, decimal Discount, decimal TaxableBefore, decimal GstRate)[] lines, decimal taxableBefore, decimal invoiceDiscount)
    {
        var remaining = invoiceDiscount;
        var last = Array.FindLastIndex(lines, x => x.TaxableBefore > 0);
        var results = new LineResult[lines.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var share = line.TaxableBefore <= 0 ? 0
                : i == last ? Math.Min(remaining, line.TaxableBefore)
                : Math.Min(Money.Round(invoiceDiscount * line.TaxableBefore / taxableBefore), Math.Min(remaining, line.TaxableBefore));
            remaining -= share;
            var taxable = line.TaxableBefore - share;
            var tax = Money.Round(taxable * line.GstRate / 100);
            results[i] = new LineResult(line.Gross, line.Discount, share, taxable, line.GstRate, tax, taxable + tax);
        }
        // Rounding on the earlier lines can leave more than the last line can hold. Place it on lines that still have room.
        for (var i = 0; remaining > 0 && i < results.Length; i++)
        {
            var extra = Math.Min(remaining, results[i].Taxable);
            if (extra <= 0) continue;
            remaining -= extra;
            var taxable = results[i].Taxable - extra;
            var tax = Money.Round(taxable * results[i].GstRate / 100);
            results[i] = results[i] with { InvoiceDiscountShare = results[i].InvoiceDiscountShare + extra, Taxable = taxable, Tax = tax, Total = taxable + tax };
        }
        return results;
    }

    private static (decimal Cgst, decimal Sgst, decimal Igst) Split(decimal tax, SupplyType supply)
    {
        if (supply == SupplyType.InterState) return (0, 0, tax);
        var cgst = Money.Round(tax / 2);
        return (cgst, tax - cgst, 0);
    }

    /// <summary>GST by rate. Odd paise are arranged so the rows always add up to the invoice's CGST and SGST.</summary>
    public static TaxSummaryRow[] Summarise(IReadOnlyList<LineResult> lines, decimal cgstTotal, SupplyType supply)
    {
        var rows = lines.GroupBy(x => x.GstRate).OrderBy(x => x.Key).Select(group =>
        {
            var (cgst, sgst, igst) = Split(group.Sum(x => x.Tax), supply);
            return new TaxSummaryRow(group.Key, group.Sum(x => x.Taxable), cgst, sgst, igst);
        }).ToArray();
        var excess = rows.Sum(x => x.Cgst) - (supply == SupplyType.InterState ? 0 : cgstTotal);
        for (var i = rows.Length - 1; excess > 0 && i >= 0; i--)
        {
            if (rows[i].Cgst <= rows[i].Sgst) continue;
            rows[i] = rows[i] with { Cgst = rows[i].Cgst - 0.01m, Sgst = rows[i].Sgst + 0.01m };
            excess -= 0.01m;
        }
        return rows;
    }
}
