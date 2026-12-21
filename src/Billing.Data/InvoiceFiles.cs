using Billing.Core;

namespace Billing.Data;

/// <summary>
/// The PDF saved for an invoice. Its place follows from the invoice alone: the program's invoices folder, then the financial year,
/// then the invoice number, such as invoices\26-27\INV-05.pdf. No path is kept in the database, so none can be left behind.
/// </summary>
public static class InvoiceFiles
{
    public static string PdfFor(AppPaths paths, string number, DateOnly date) =>
        Path.Combine(paths.Invoices, FinancialYear.Of(date).Label, number.Replace('/', '-') + ".pdf");

    /// <summary>
    /// Removes the PDF of this invoice and any unfinished copy of it. Returns the file removed, or null when there was none.
    /// Refuses any path that is not a PDF directly inside a year folder of this program's own invoices folder.
    /// </summary>
    public static string? RemovePdf(AppPaths paths, string number, DateOnly date)
    {
        var file = Path.GetFullPath(PdfFor(paths, number, date));
        var root = Path.GetFullPath(paths.Invoices).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var year = Path.GetDirectoryName(file)!;
        if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetDirectoryName(year) + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase) || ProtectedPaths.Contains(file))
            throw new BillingException($"The PDF of {number} is not in this program's invoices folder, so it was not touched.");
        var unfinished = file + ".part";
        if (File.Exists(unfinished)) File.Delete(unfinished);
        if (!File.Exists(file)) return null;
        // A folder link could lead elsewhere. Only an ordinary file is removed.
        if (new FileInfo(file).Attributes.HasFlag(FileAttributes.ReparsePoint) || new DirectoryInfo(year).Attributes.HasFlag(FileAttributes.ReparsePoint) || new DirectoryInfo(root).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new BillingException($"The PDF of {number} is reached through a folder link, so it was not touched.");
        File.Delete(file);
        return file;
    }
}
