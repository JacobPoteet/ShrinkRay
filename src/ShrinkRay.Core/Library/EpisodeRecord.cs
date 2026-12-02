using ShrinkRay.Core.Media;

namespace ShrinkRay.Core.Library;

/// <summary>What a scan learned about one episode file.</summary>
/// <param name="Season">The season number; 0 for specials and files whose season is unknown.</param>
/// <param name="Code">Such as <c>S01E03</c>, or the file name when it carries no episode number.</param>
/// <param name="VideoCodec">ffprobe's codec name for the main video stream, such as <c>h264</c>.</param>
/// <param name="SkipMessage">Why the file cannot be encoded. Empty when it can.</param>
/// <param name="ModifiedUtc">The file's last write time when scanned. Null when unknown.</param>
/// <param name="Width">The main video stream's width. Null when unknown, such as in a probe cached before it was kept.</param>
/// <param name="Height">The main video stream's height. Null when unknown.</param>
/// <param name="IsHdr">The main video stream has an HDR transfer. Null when unknown.</param>
public sealed record EpisodeRecord(
    string Path,
    int Season,
    int? Episode,
    string Code,
    string Title,
    long SizeBytes,
    double? DurationSeconds,
    double? FrameRate,
    string VideoCodec,
    bool IsEligible,
    string SkipMessage,
    DateTime? ModifiedUtc = null,
    int? Width = null,
    int? Height = null,
    bool? IsHdr = null)
{
    /// <summary>Frames to encode, from duration and frame rate. Null when either is unknown.</summary>
    public long? FrameCount => DurationSeconds is { } d && FrameRate is { } r && d > 0 && r > 0
        ? (long)Math.Round(d * r)
        : null;

    /// <summary>True when the main video stream is already HEVC, AV1 or VP9.</summary>
    public bool IsEfficientCodec => VideoCodec is "hevc" or "av1" or "vp9";
}

/// <summary>
/// Every episode file found under one show folder, in season and episode order. A film is one
/// too: its versions and parts are the episodes, all in season 0.
/// </summary>
/// <param name="Name">The show's or film's folder name, or a loose film file's name.</param>
/// <param name="Folder">Where it was read from: the show or film folder, or a loose film file.</param>
public sealed record ShowScan(string Name, string Folder, IReadOnlyList<EpisodeRecord> Episodes, LibraryKind Kind = LibraryKind.Tv)
{
    /// <summary>
    /// Names the show or film across both libraries: the name for TV, as it always was, and the
    /// name behind a prefix for a film, so a film never takes a show's queue place or settings.
    /// </summary>
    public string Key => KeyFor(Kind, Name);

    public bool IsFilm => Kind == LibraryKind.Film;

    public static string KeyFor(LibraryKind kind, string name) => kind == LibraryKind.Film ? FilmKeyPrefix + name : name;

    /// <summary>The library and name a key stands for.</summary>
    public static (LibraryKind Kind, string Name) ParseKey(string key) =>
        key.StartsWith(FilmKeyPrefix, StringComparison.OrdinalIgnoreCase)
            ? (LibraryKind.Film, key[FilmKeyPrefix.Length..])
            : (LibraryKind.Tv, key);

    private const string FilmKeyPrefix = "film:";
}
