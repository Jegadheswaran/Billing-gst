using System.Text.RegularExpressions;

namespace Billing.Core;

public static partial class Gst
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    public static readonly IReadOnlyDictionary<string, string> States = new SortedDictionary<string, string>
    {
        ["01"] = "Jammu and Kashmir", ["02"] = "Himachal Pradesh", ["03"] = "Punjab", ["04"] = "Chandigarh", ["05"] = "Uttarakhand",
        ["06"] = "Haryana", ["07"] = "Delhi", ["08"] = "Rajasthan", ["09"] = "Uttar Pradesh", ["10"] = "Bihar", ["11"] = "Sikkim",
        ["12"] = "Arunachal Pradesh", ["13"] = "Nagaland", ["14"] = "Manipur", ["15"] = "Mizoram", ["16"] = "Tripura", ["17"] = "Meghalaya",
        ["18"] = "Assam", ["19"] = "West Bengal", ["20"] = "Jharkhand", ["21"] = "Odisha", ["22"] = "Chhattisgarh", ["23"] = "Madhya Pradesh",
        ["24"] = "Gujarat", ["26"] = "Dadra and Nagar Haveli and Daman and Diu", ["27"] = "Maharashtra", ["29"] = "Karnataka", ["30"] = "Goa",
        ["31"] = "Lakshadweep", ["32"] = "Kerala", ["33"] = "Tamil Nadu", ["34"] = "Puducherry", ["35"] = "Andaman and Nicobar Islands",
        ["36"] = "Telangana", ["37"] = "Andhra Pradesh", ["38"] = "Ladakh", ["97"] = "Other Territory",
    };

    [GeneratedRegex(@"^\d{2}[A-Z]{5}\d{4}[A-Z][1-9A-Z][A-Z][0-9A-Z]$")]
    private static partial Regex GstinPattern();

    [GeneratedRegex(@"^\d{4}(\d{2}){0,2}$")]
    private static partial Regex CodePattern();

    public static string NormaliseGstin(string? value) => (value ?? "").Replace(" ", "").ToUpperInvariant();

    /// <summary>Returns a message describing the problem, or null when the GSTIN is well formed and its check character is right.</summary>
    public static string? CheckGstin(string? value)
    {
        var gstin = NormaliseGstin(value);
        if (gstin.Length != 15) return "A GSTIN has 15 characters.";
        if (!GstinPattern().IsMatch(gstin)) return "This is not a valid GSTIN format.";
        if (!States.ContainsKey(gstin[..2])) return $"{gstin[..2]} is not a known state code.";
        return CheckCharacter(gstin) == gstin[14] ? null : "The GSTIN's last character does not match. Check for a typing mistake.";
    }

    private static char CheckCharacter(string gstin)
    {
        var sum = 0;
        for (var i = 0; i < 14; i++)
        {
            var product = Alphabet.IndexOf(gstin[i]) * (i % 2 == 0 ? 1 : 2);
            sum += product / 36 + product % 36;
        }
        return Alphabet[(36 - sum % 36) % 36];
    }

    /// <summary>HSN codes have 4, 6 or 8 digits. SAC codes have 6 digits and begin with 99.</summary>
    public static bool IsHsnOrSac(string value) => CodePattern().IsMatch(value);

    public static SupplyType SupplyFor(string companyState, string placeOfSupply) =>
        companyState == placeOfSupply ? SupplyType.IntraState : SupplyType.InterState;
}
