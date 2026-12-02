using ShrinkRay.Core.Media;

namespace ShrinkRay.Core.Library;

/// <summary>
/// Size estimates that learn from the ledger. Shows differ widely at the same CQ, so a show with
/// replaced episodes is estimated from its own results, and one without from its library's.
/// Films learn apart from TV, since grainy film shrinks differently from a TV episode.
/// Both are kept as a factor on <see cref="SizeEstimate"/>'s measured curve, so a result at one
/// CQ also moves the estimate at another. Immutable: build a new one when the ledger changes.
/// </summary>
public sealed class SizeModel
{
    /// <summary>Replaced files a library needs before its own results beat the measured clips.</summary>
    public const int LibrarySample = 5;

    private const double MinRatio = 0.1;
    private const double MaxRatio = 0.95;

    // Keyed by ShowScan.Key, so a film and a show with the same name never share a factor.
    private readonly Dictionary<string, (double Factor, int Episodes)> _items;
    private readonly double _tv;
    private readonly double _film;

    private SizeModel(Dictionary<string, (double Factor, int Episodes)> items, double tv, double film)
    {
        _items = items;
        _tv = tv;
        _film = film;
    }

    /// <summary>The measured curve alone.</summary>
    public static SizeModel Empty { get; } = new(new(StringComparer.OrdinalIgnoreCase), 1, 1);

    /// <param name="libraryRoot">Names each entry's show, as the scan does.</param>
    public static SizeModel From(IEnumerable<LedgerEntry> entries, string? libraryRoot) => From(entries, libraryRoot, null);

    /// <param name="libraryRoot">Names each TV entry's show, as the scan does.</param>
    /// <param name="filmRoot">Names each film entry's film. Entries outside it count as TV.</param>
    public static SizeModel From(IEnumerable<LedgerEntry> entries, string? libraryRoot, string? filmRoot)
    {
        var usable = entries
            .Where(e => e.OriginalBytes > 0 && e.NewBytes > 0 && e.NewBytes <= e.OriginalBytes)
            .Select(e => (Entry: e, Place: LibraryPlace.Locate(e.Path, libraryRoot, filmRoot)))
            .ToList();

        // Bytes written over the bytes the curve expected, so a big file counts for more.
        static double Factor(IEnumerable<LedgerEntry> group) =>
            group.Sum(e => (double)e.NewBytes) / group.Sum(e => e.OriginalBytes * SizeEstimate.RatioFor(e.Cq));

        double LibraryFactor(LibraryKind kind)
        {
            var own = usable.Where(u => u.Place.Kind == kind).Select(u => u.Entry).ToList();
            return own.Count >= LibrarySample ? Factor(own) : 1;
        }

        var items = usable
            .Where(u => !string.IsNullOrEmpty(u.Place.Name))
            .GroupBy(u => ShowScan.KeyFor(u.Place.Kind, u.Place.Name!), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (Factor(g.Select(u => u.Entry)), g.Count()), StringComparer.OrdinalIgnoreCase);
        return new SizeModel(items, LibraryFactor(LibraryKind.Tv), LibraryFactor(LibraryKind.Film));
    }

    /// <summary>Output size over source size expected for a show's or film's files at a CQ.</summary>
    /// <param name="key">The show's or film's <see cref="ShowScan.Key"/>.</param>
    public double RatioFor(string? key, int cq)
    {
        var fallback = key is not null && ShowScan.ParseKey(key).Kind == LibraryKind.Film ? _film : _tv;
        var factor = key is not null && _items.TryGetValue(key, out var own) ? own.Factor : fallback;
        return Math.Clamp(SizeEstimate.RatioFor(cq) * factor, MinRatio, MaxRatio);
    }

    /// <summary>How many of the show's or film's own replaced files the estimate rests on.</summary>
    public int EpisodesBehind(string? key) => key is not null && _items.TryGetValue(key, out var own) ? own.Episodes : 0;
}
