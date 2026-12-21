using System.Text.RegularExpressions;

namespace Billing.Core;

/// <summary>Financial year from 1 April to 31 March.</summary>
public readonly record struct FinancialYear(int StartYear)
{
    public static FinancialYear Of(DateOnly date) => new(date.Month >= 4 ? date.Year : date.Year - 1);
    public DateOnly Start => new(StartYear, 4, 1);
    public DateOnly End => new(StartYear + 1, 3, 31);
    public string Label => $"{StartYear % 100:00}-{(StartYear + 1) % 100:00}";
}

/// <param name="Prefix">For example INV, giving INV-01, or INV/26-27/01 with the year. May be empty.</param>
/// <param name="IncludeYear">Adds the financial year and restarts the counter every April.</param>
public sealed partial record NumberFormat(string Prefix, bool IncludeYear, int Digits = 2)
{
    public const int MaximumLength = 16;

    [GeneratedRegex(@"^[A-Za-z0-9/-]{1,16}$")]
    private static partial Regex Allowed();

    public string SeriesFor(DateOnly date) => string.Concat(
        Prefix.Length > 0 ? Prefix + (IncludeYear ? "/" : "-") : "", IncludeYear ? FinancialYear.Of(date).Label + "/" : "");

    public string Format(DateOnly date, long counter)
    {
        var number = SeriesFor(date) + counter.ToString().PadLeft(Digits, '0');
        return Check(number) is { } problem ? throw new BillingException(problem) : number;
    }

    /// <summary>The counter inside a number of this series, or null when the number belongs to another series.</summary>
    public long? CounterOf(DateOnly date, string number)
    {
        var series = SeriesFor(date);
        return number.StartsWith(series, StringComparison.OrdinalIgnoreCase)
            && number.Length - series.Length is > 0 and <= 12 && number[series.Length..].All(char.IsAsciiDigit)
            ? long.Parse(number[series.Length..]) : null;
    }

    public static string? Check(string number) =>
        number.Length == 0 ? "Enter an invoice number."
        : number.Length > MaximumLength ? $"The invoice number {number} has {number.Length} characters. GST allows at most {MaximumLength}."
        : Allowed().IsMatch(number) ? null
        : "An invoice number may contain only letters, digits, - and /.";
}
