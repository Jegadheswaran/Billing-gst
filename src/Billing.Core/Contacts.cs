using System.Net.Mail;
using System.Security.Cryptography;

namespace Billing.Core;

/// <summary>The two ways a person is reached: their email and their Indian mobile number.</summary>
public enum Channel { Email, Sms }

public static class Contacts
{
    /// <summary>Lower case and trimmed, or an exception that says what is wrong.</summary>
    public static string Email(string text)
    {
        var email = text.Trim();
        if (email.Length is 0) throw new BillingException("Enter the email address.");
        if (email.Length > 254 || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email || !email.Contains('.', StringComparison.Ordinal) || email.EndsWith('.'))
            throw new BillingException($"{email} is not an email address.");
        return email.ToLowerInvariant();
    }

    /// <summary>An Indian mobile number as +91 and ten digits. Accepts spaces, dashes, a leading 0, 91 or +91.</summary>
    public static string Mobile(string text)
    {
        var digits = new string([.. text.Where(char.IsAsciiDigit)]);
        if (digits.Length == 0) throw new BillingException("Enter the mobile number.");
        if (digits.Length == 12 && digits.StartsWith("91", StringComparison.Ordinal)) digits = digits[2..];
        else if (digits.Length == 11 && digits[0] == '0') digits = digits[1..];
        if (digits.Length != 10 || digits[0] is < '6' or > '9' || text.Any(x => !char.IsAsciiDigit(x) && x is not (' ' or '-' or '+')))
            throw new BillingException($"{text.Trim()} is not an Indian mobile number. Enter the 10 digits, such as 98765 43210.");
        return "+91" + digits;
    }

    /// <summary>Shown on screen, so a code is never sent to a place the person cannot recognise, and the full address is not repeated.</summary>
    public static string Mask(Channel channel, string destination)
    {
        if (destination.Length == 0) return "Not given";
        if (channel == Channel.Sms) return destination.Length >= 4 ? $"+91 ••••• •{destination[^4..]}" : "•••";
        var at = destination.IndexOf('@');
        if (at <= 0) return "•••";
        var name = destination[..at];
        return $"{name[0]}{new string('•', Math.Clamp(name.Length - 1, 2, 6))}{destination[at..]}";
    }

    public static string Show(Channel channel) => channel == Channel.Email ? "Email" : "Mobile";
}

/// <summary>One-time codes. Eight digits from the system's secure random source; only a salted, slow hash is kept.</summary>
public static class OneTimeCodes
{
    public const int Digits = 8;
    private const int Rounds = 100_000;

    public static string New() => RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8", System.Globalization.CultureInfo.InvariantCulture);

    public static string Hash(string code) => Passwords.Hash(Normalise(code), Rounds);

    public static bool Verify(string typed, string stored) => Passwords.Verify(Normalise(typed), stored);

    /// <summary>Spaces and dashes typed between the digits are ignored.</summary>
    public static string Normalise(string code) => new([.. code.Where(char.IsAsciiDigit)]);
}
