namespace Billing.Core;

/// <summary>Helpers that work out a quantity from sheet dimensions in millimetres.</summary>
public static class SheetMetal
{
    /// <summary>Usual densities in grams per cubic centimetre.</summary>
    public static readonly IReadOnlyDictionary<string, decimal> Materials = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
    {
        ["Mild steel"] = 7.85m, ["Galvanised steel"] = 7.85m, ["Stainless steel 202"] = 7.80m, ["Stainless steel 304"] = 7.93m, ["Stainless steel 316"] = 7.98m,
        ["Aluminium"] = 2.71m, ["Brass"] = 8.50m, ["Copper"] = 8.96m,
    };

    /// <summary>Ways of charging. A lump sum is one job.</summary>
    public static readonly IReadOnlyList<string> Units = ["piece", "kg", "sq ft", "metre", "hour", "lump sum"];

    /// <summary>The quantity for a size, when the unit is charged by weight or area.</summary>
    public static decimal QuantityFor(string unit, string material, decimal? thickness, decimal? length, decimal? width, decimal pieces)
    {
        if (length is not > 0 || width is not > 0) throw new BillingException("Enter the length and width in mm.");
        if (pieces <= 0) throw new BillingException("Enter the number of pieces.");
        if (unit == "sq ft") return SquareFeet(length.Value, width.Value, pieces);
        if (unit != "kg") throw new BillingException("The quantity can be worked out only for kg and sq ft.");
        if (thickness is not > 0) throw new BillingException("Enter the thickness in mm.");
        if (!Materials.TryGetValue(material.Trim(), out var density)) throw new BillingException("Choose a material from the list, so that its weight is known.");
        return WeightKg(length.Value, width.Value, thickness.Value, density, pieces);
    }

    /// <param name="density">Grams per cubic centimetre, for example 7.85 for mild steel.</param>
    public static decimal WeightKg(decimal length, decimal width, decimal thickness, decimal density, decimal pieces = 1) =>
        Quantity(length * width * thickness * density / 1_000_000m * pieces);

    public static decimal SquareFeet(decimal length, decimal width, decimal pieces = 1) => Quantity(length * width / 92_903.04m * pieces);

    private static decimal Quantity(decimal value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);
}
