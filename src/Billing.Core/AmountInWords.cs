namespace Billing.Core;

public static class AmountInWords
{
    private static readonly string[] Small =
    [
        "", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve", "Thirteen",
        "Fourteen", "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen",
    ];
    private static readonly string[] Tens = ["", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"];

    /// <summary>For example: Rupees One Lakh Five Thousand and Fifty Paise Only.</summary>
    public static string Rupees(decimal amount)
    {
        if (amount < 0) return "Minus " + Rupees(-amount);
        var paise = Money.ToPaise(Money.Round(amount));
        var (rupees, rest) = (paise / 100, (int)(paise % 100));
        if (rupees == 0 && rest > 0) return $"{BelowHundred(rest)} Paise Only";
        var words = "Rupees " + (rupees == 0 ? "Zero" : Whole(rupees));
        return rest == 0 ? $"{words} Only" : $"{words} and {BelowHundred(rest)} Paise Only";
    }

    private static string Whole(long value)
    {
        var parts = new List<string>();
        if (value >= 10_000_000) { parts.Add(Whole(value / 10_000_000) + " Crore"); value %= 10_000_000; }
        if (value >= 100_000) { parts.Add(BelowHundred((int)(value / 100_000)) + " Lakh"); value %= 100_000; }
        if (value >= 1_000) { parts.Add(BelowHundred((int)(value / 1_000)) + " Thousand"); value %= 1_000; }
        if (value >= 100) { parts.Add(Small[value / 100] + " Hundred"); value %= 100; }
        if (value > 0) parts.Add(BelowHundred((int)value));
        return string.Join(' ', parts);
    }

    private static string BelowHundred(int value) =>
        value < 20 ? Small[value] : value % 10 == 0 ? Tens[value / 10] : $"{Tens[value / 10]} {Small[value % 10]}";
}
