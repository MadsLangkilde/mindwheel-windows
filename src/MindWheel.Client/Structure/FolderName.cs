namespace MindWheel.Client.Structure;

/// <summary>
/// A folder's name and where it is, shortened for a card's line: <c>~/work/other</c> is "other" in "~/work",
/// <c>~/projects/clients/acme/app</c> is "app" in "…/acme" (as <c>ForeignFolders.shortName</c> on the Mac).
/// </summary>
public static class FolderName
{
    public static (string Name, string Parent) Short(string path)
    {
        var sep = path.Contains('/') || !path.Contains('\\') ? '/' : '\\';
        var trimmed = path.Length > 1 ? path.TrimEnd('/', '\\') : path;
        var cut = trimmed.LastIndexOfAny(['/', '\\']);
        if (cut < 0) return (trimmed, sep.ToString());
        var name = trimmed[(cut + 1)..];
        var parent = trimmed[..cut];
        if (parent.Length == 0) return (name, sep.ToString());
        var parts = parent.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return (name, parts.Length <= 2 ? parent : $"…{sep}{parts[^1]}");
    }
}
