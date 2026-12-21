namespace Billing.Core;

/// <summary>Exact money arithmetic. Half a paisa always rounds away from zero.</summary>
public static class Money
{
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal RoundToRupee(decimal value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);

    public static long ToPaise(decimal rupees) => ToScaled(rupees, 100, "Amount");
    public static decimal FromPaise(long paise) => paise / 100m;

    private static readonly System.Globalization.NumberFormatInfo Indian = new() { NumberGroupSizes = [3, 2], NumberDecimalDigits = 2, NegativeSign = "-" };

    /// <summary>With Indian grouping, for example 1,05,000.50.</summary>
    public static string Show(decimal amount) => amount.ToString("N2", Indian);

    /// <summary>For example ₹1,05,000.50.</summary>
    public static string Rupees(decimal amount) => amount < 0 ? "-₹" + Show(-amount) : "₹" + Show(amount);

    /// <summary>A quantity, size or rate of tax without needless zeros.</summary>
    public static string Plain(decimal value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Converts to a whole number of small units, refusing values that would lose precision.</summary>
    public static long ToScaled(decimal value, int scale, string name)
    {
        var scaled = value * scale;
        if (scaled != decimal.Truncate(scaled))
            throw new BillingException($"{name} has too many decimal places.");
        return decimal.ToInt64(scaled);
    }
}

/// <summary>A problem the user can understand and correct. The message is shown as written.</summary>
public class BillingException(string message) : Exception(message);
