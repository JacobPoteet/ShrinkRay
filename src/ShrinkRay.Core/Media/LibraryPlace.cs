namespace ShrinkRay.Core.Media;

/// <summary>Which library a file sits in, and the show or film it belongs to.</summary>
/// <param name="Name">The show's or film's folder name, or null when unknown.</param>
public readonly record struct LibraryPlace(LibraryKind Kind, string? Name)
{
    /// <summary>
    /// Places a file. A file under the film root is a film, and anything else is TV, as it was
    /// before films. When one root sits inside the other, the deeper one wins.
    /// </summary>
    public static LibraryPlace Locate(string path, string? tvRoot, string? filmRoot)
    {
        var inFilm = RelativeParts(path, filmRoot) is not null;
        var inTv = RelativeParts(path, tvRoot) is not null;
        var film = inFilm && (!inTv || Trim(filmRoot!).Length >= Trim(tvRoot!).Length);
        return film
            ? new LibraryPlace(LibraryKind.Film, FilmFolder.NameFor(path, filmRoot))
            : new LibraryPlace(LibraryKind.Tv, ShowFolder.NameFor(path, tvRoot));
    }

    /// <summary>The path's folders and file name below <paramref name="root"/>, or null when it is not under it.</summary>
    internal static string[]? RelativeParts(string path, string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        var prefix = Trim(root) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? path[prefix.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
            : null;
    }

    private static string Trim(string root) => root.TrimEnd('\\', '/');
}
