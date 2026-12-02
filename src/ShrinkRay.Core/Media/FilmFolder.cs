namespace ShrinkRay.Core.Media;

/// <summary>Finds the film a file belongs to, the key for per-film settings.</summary>
public static class FilmFolder
{
    /// <summary>
    /// Under the film library root, the film is the first folder below the root, or the file's
    /// own name for a loose file at the root. Outside the root, the film is the file's folder.
    /// </summary>
    public static string? NameFor(string filePath, string? filmRoot)
    {
        if (LibraryPlace.RelativeParts(filePath, filmRoot) is { } parts)
        {
            return parts.Length >= 2 ? parts[0] : Path.GetFileNameWithoutExtension(filePath);
        }

        var folder = Path.GetDirectoryName(filePath);
        var name = string.IsNullOrEmpty(folder) ? "" : Path.GetFileName(folder);
        return name.Length == 0 ? null : name;
    }
}
