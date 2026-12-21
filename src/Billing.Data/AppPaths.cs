using Billing.Core;

namespace Billing.Data;

/// <summary>Every location the application writes to. All of them are inside one data folder.</summary>
public sealed class AppPaths
{
    public const string MarkerFile = "gst-billing.root";

    public string Root { get; }
    public string Database => Path.Combine(Root, "database", "gst-billing.db");
    public string Installation => Path.Combine(Root, "config", "installation.json");
    public string Backups => Path.Combine(Root, "backups");
    public string Invoices => Path.Combine(Root, "invoices");
    public string Logs => Path.Combine(Root, "logs");
    /// <summary>How email is sent. Holds no passwords: those come from the encrypted store or environment variables it names.</summary>
    public string Messaging => Path.Combine(Root, "config", "messaging.json");

    public AppPaths(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        ProtectedPaths.Refuse(Root);
    }

    /// <summary>Uses the marked folder at or up to three levels above the program. Without one, the program's own folder.</summary>
    public static AppPaths ForProgram(string programFolder)
    {
        var folder = new DirectoryInfo(programFolder);
        for (var level = 0; level <= 3 && folder is not null; level++, folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, MarkerFile))) return new AppPaths(folder.FullName);
        return new AppPaths(programFolder);
    }
}

/// <summary>Locations belonging to the earlier billing software. This application never reads or writes inside them.</summary>
public static class ProtectedPaths
{
    private static readonly string[] Locations =
    [
        @"F:\new billinhg\re fine", @"F:\re fine", @"F:\billing", @"F:\ledgerlane backup", @"F:\mm bill",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BILLS"),
    ];

    public static bool Contains(string path)
    {
        var full = Path.GetFullPath(path);
        return new[] { full, ResolveLinks(full) }.Any(candidate =>
            Locations.Any(location => IsInside(candidate, location))
            // Covers "ledgerlane-billing" in AppData and "LedgerLane Backups" in Documents, wherever they are.
            || candidate.Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith("ledgerlane", StringComparison.OrdinalIgnoreCase))
            // The old invoices, in any Windows user's Documents.
            || (candidate + "\\").Contains(@"\Documents\BILLS\", StringComparison.OrdinalIgnoreCase));
    }

    public static void Refuse(string path)
    {
        if (Contains(path))
            throw new BillingException($"{path} belongs to the earlier billing software. GST Billing does not use that location.");
    }

    private static bool IsInside(string path, string folder) =>
        (Path.TrimEndingDirectorySeparator(path) + "\\").StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Follows folder links, so a linked folder cannot lead into a protected location.</summary>
    private static string ResolveLinks(string path)
    {
        var rest = new Stack<string>();
        for (var folder = new DirectoryInfo(path); folder.Parent is not null; folder = folder.Parent)
        {
            if (folder.Exists && folder.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                return ResolveLinks(Path.Combine([target.FullName, .. rest]));
            rest.Push(folder.Name);
        }
        return path;
    }
}
