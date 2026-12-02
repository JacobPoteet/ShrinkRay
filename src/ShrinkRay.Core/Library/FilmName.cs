using System.Globalization;
using System.Text.RegularExpressions;

namespace ShrinkRay.Core.Library;

/// <summary>
/// Title, year, edition and part read from a film's file name, such as
/// <c>Example Film (1999) {edition-Director's Cut} - pt1.mkv</c> or the scene style
/// <c>Example.Film.1999.1080p.BluRay.x264.mkv</c>.
/// </summary>
public sealed partial record FilmName(string Title, int? Year, string Edition, int? Part)
{
    [GeneratedRegex(@"\{edition-(?<e>[^}]+)\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditionTag();

    [GeneratedRegex(@"\{[^}]*\}|\[[^\]]*\]", RegexOptions.CultureInvariant)]
    private static partial Regex OtherTags();

    [GeneratedRegex(@"[ ._-]+(?:cd|disc|disk|dvd|part|pt)[ ._-]?(?<p>\d{1,2})(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PartTag();

    [GeneratedRegex(@"[ ._(\[-](?<y>(?:19|20)\d{2})(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex YearTag();

    /// <summary>Plex's suffixes for extras kept beside the film, such as <c>Film-trailer.mkv</c>.</summary>
    private static readonly string[] ExtraSuffixes =
    [
        "-behindthescenes", "-deleted", "-featurette", "-interview", "-scene", "-short", "-trailer", "-other", "-sample",
    ];

    /// <summary>The title with its year, as Plex names a film folder: <c>Example Film (1999)</c>.</summary>
    public string TitleWithYear => Year is { } y ? string.Create(CultureInfo.InvariantCulture, $"{Title} ({y})") : Title;

    /// <summary>The title with its year, edition and part, for a list row.</summary>
    public string Display
    {
        get
        {
            var parts = new List<string> { TitleWithYear };
            if (Edition.Length > 0)
            {
                parts.Add(Edition);
            }

            if (Part is { } p)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"Part {p}"));
            }

            return string.Join(" · ", parts);
        }
    }

    public static FilmName Parse(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);

        var edition = EditionTag().Match(stem) is { Success: true } e ? e.Groups["e"].Value.Trim() : "";
        stem = OtherTags().Replace(stem, " ");

        int? part = null;
        if (PartTag().Match(stem) is { Success: true } p)
        {
            part = int.Parse(p.Groups["p"].Value, CultureInfo.InvariantCulture);
            stem = stem[..p.Index] + stem[(p.Index + p.Length)..];
        }

        // The year is the last one in the name, so a title that is a year (2001, 1917) stays the title.
        int? year = null;
        var title = stem;
        var years = YearTag().Matches(stem);
        for (var i = years.Count - 1; i >= 0; i--)
        {
            var match = years[i];
            if (match.Index > 0)
            {
                year = int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture);
                title = stem[..match.Index];
                break;
            }
        }

        return new FilmName(Clean(title), year, edition, part);
    }

    /// <summary>True for an extra kept beside the film, such as a trailer or a sample.</summary>
    public static bool IsExtra(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        return stem.Equals("sample", StringComparison.OrdinalIgnoreCase)
            || ExtraSuffixes.Any(s => stem.EndsWith(s, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A short name for a picture size, from the frame rather than the height alone, so a 4K film
    /// cropped to 3840 by 1600 still reads 2160p.
    /// </summary>
    public static string Resolution(int? width, int? height) => (width ?? 0, height ?? 0) switch
    {
        (0, 0) => "",
        var (w, h) when w >= 3200 || h >= 2000 => "2160p",
        var (w, h) when w >= 1700 || h >= 1000 => "1080p",
        var (w, h) when w >= 1200 || h >= 700 => "720p",
        _ => "SD",
    };

    // Scene-style names use dots for spaces.
    private static string Clean(string text)
    {
        var t = text.Trim(' ', '-', '.', '_', '(');
        if (!t.Contains(' ') && (t.Contains('.') || t.Contains('_')))
        {
            t = t.Replace('.', ' ').Replace('_', ' ');
        }

        return Regex.Replace(t, @"\s{2,}", " ").Trim(' ', '-', '.', '_', '(');
    }
}
