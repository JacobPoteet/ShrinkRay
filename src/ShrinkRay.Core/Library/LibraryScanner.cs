using ShrinkRay.Core.Media;

namespace ShrinkRay.Core.Library;

/// <summary>
/// Finds show folders under a library root, or takes the root as the one show when it is a
/// show folder, and probes each episode, reusing cached probes for files whose size and last
/// write time have not changed. Lists and reads films the same way, one folder or loose file each.
/// </summary>
public sealed class LibraryScanner
{
    /// <summary>Files with these extensions are probed. Unsupported ones show up as skipped.</summary>
    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".ts", ".m2ts", ".webm", ".mpg", ".mpeg",
    };

    // Plex extras folders hold trailers and featurettes, not episodes.
    private static readonly HashSet<string> ExtrasFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Behind The Scenes", "Deleted Scenes", "Featurettes", "Interviews", "Scenes", "Shorts", "Trailers", "Other", "Extras",
        "System Volume Information",
    };

    private const int MaxDepth = 3;

    private readonly ILibraryDisk _disk;
    private readonly IMediaProbe _probe;
    private readonly ProbeCache _cache;
    private readonly int _parallelism;
    private readonly Action<Exception>? _onUnreadable;

    /// <param name="parallelism">Probes run at once. ffprobe on a share is mostly waiting on the network.</param>
    /// <param name="onUnreadable">Told why a file could not be probed. The row only says so in words.</param>
    public LibraryScanner(ILibraryDisk disk, IMediaProbe probe, ProbeCache cache, int parallelism = 4, Action<Exception>? onUnreadable = null)
    {
        _onUnreadable = onUnreadable;
        _disk = disk;
        _probe = probe;
        _cache = cache;
        _parallelism = Math.Max(1, parallelism);
    }

    /// <summary>
    /// True for folders a scan skips: hidden and system folders (<c>.x</c>, <c>@eaDir</c>,
    /// <c>#recycle</c>, <c>$RECYCLE.BIN</c>) and Plex extras folders.
    /// </summary>
    public static bool IsSkippedFolder(string name) =>
        name.Length == 0 || name[0] is '.' or '@' or '#' or '$' || ExtrasFolders.Contains(name);

    /// <summary>
    /// True when a folder is one show rather than a TV root: it holds a season folder
    /// (<c>Season 1</c>, <c>Specials</c>, <c>S01</c>) or a video file named with an episode
    /// code such as <c>S01E03</c>.
    /// </summary>
    public static bool IsShowFolder(ILibraryDisk disk, string folder) =>
        disk.EnumerateDirectories(folder).Any(d => ShowFolder.IsSeasonFolder(Path.GetFileName(d)))
        || disk.EnumerateFiles(folder).Any(f => VideoExtensions.Contains(Path.GetExtension(f)) && EpisodeName.Parse(f).Episode is not null);

    /// <summary>
    /// The show folders in the library, by name. A library root that is itself a show folder
    /// (see <see cref="IsShowFolder"/>) lists just that one show.
    /// </summary>
    public IReadOnlyList<string> ListShowFolders(string libraryRoot)
    {
        if (IsShowFolder(_disk, libraryRoot))
        {
            return [libraryRoot.TrimEnd('\\', '/')];
        }

        return _disk.EnumerateDirectories(libraryRoot)
            .Where(d => !IsSkippedFolder(Path.GetFileName(d)))
            .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The films in a film library, by name: each folder under the root, and each video file
    /// loose at the root.
    /// </summary>
    public IReadOnlyList<string> ListFilms(string filmRoot) =>
        _disk.EnumerateDirectories(filmRoot)
            .Where(d => !IsSkippedFolder(Path.GetFileName(d)))
            .Concat(_disk.EnumerateFiles(filmRoot).Where(f => VideoExtensions.Contains(Path.GetExtension(f)) && !FilmName.IsExtra(f)))
            .OrderBy(NameOf, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Reads a show folder, or a film folder or loose film file.</summary>
    public Task<ShowScan> ScanAsync(LibraryKind kind, string location, CancellationToken cancellationToken) =>
        kind == LibraryKind.Film ? ScanFilmAsync(location, cancellationToken) : ScanShowAsync(location, cancellationToken);

    public async Task<ShowScan> ScanShowAsync(string showFolder, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        Collect(showFolder, 0, files);
        var records = await ReadAllAsync(files, LibraryKind.Tv, cancellationToken).ConfigureAwait(false);

        var episodes = records
            .OrderBy(r => r.Season)
            .ThenBy(r => r.Episode ?? int.MaxValue)
            .ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ShowScan(NameOf(showFolder), showFolder, episodes);
    }

    /// <summary>
    /// Reads one film: every version and part in its folder, without trailers and other extras,
    /// or just the file for a film loose at the library root.
    /// </summary>
    public async Task<ShowScan> ScanFilmAsync(string location, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var loose = !_disk.DirectoryExists(location) && VideoExtensions.Contains(Path.GetExtension(location));
        if (loose)
        {
            files.Add(location);
        }
        else
        {
            Collect(location, 0, files);
            files.RemoveAll(FilmName.IsExtra);
        }

        var records = await ReadAllAsync(files, LibraryKind.Film, cancellationToken).ConfigureAwait(false);
        var versions = records
            .OrderBy(r => r.Episode ?? 0)
            .ThenByDescending(r => r.Width ?? 0)
            .ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var name = loose ? Path.GetFileNameWithoutExtension(location) : NameOf(location);
        return new ShowScan(name, location, versions, LibraryKind.Film);
    }

    private static string NameOf(string location) => Path.GetFileName(location.TrimEnd('\\', '/'));

    private async Task<IReadOnlyList<EpisodeRecord>> ReadAllAsync(List<string> files, LibraryKind kind, CancellationToken cancellationToken)
    {
        var records = new EpisodeRecord?[files.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = _parallelism, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), options, async (i, token) =>
            records[i] = await ReadAsync(files[i], kind, token).ConfigureAwait(false)).ConfigureAwait(false);
        return records.OfType<EpisodeRecord>().ToList();
    }

    private void Collect(string folder, int depth, List<string> files)
    {
        files.AddRange(_disk.EnumerateFiles(folder).Where(f => VideoExtensions.Contains(Path.GetExtension(f))));
        if (depth >= MaxDepth)
        {
            return;
        }

        foreach (var sub in _disk.EnumerateDirectories(folder))
        {
            if (!IsSkippedFolder(Path.GetFileName(sub)))
            {
                Collect(sub, depth + 1, files);
            }
        }
    }

    private async Task<EpisodeRecord?> ReadAsync(string path, LibraryKind kind, CancellationToken cancellationToken)
    {
        if (_disk.Stamp(path) is not { } stamp)
        {
            return null;
        }

        var probe = _cache.Get(path, stamp);
        if (probe is null)
        {
            try
            {
                probe = await ProbeAsync(path, stamp, cancellationToken).ConfigureAwait(false);
                _cache.Put(path, probe);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _onUnreadable?.Invoke(ex);
                // Not cached: a share that dropped for a moment should get another try next scan.
                probe = new CachedProbe(stamp.Size, stamp.LastWriteUtc, "", false, "Could not probe: " + ex.Message, null, null);
            }
        }

        int season;
        int? episode;
        string code, title;
        if (kind == LibraryKind.Film)
        {
            // A film's row is its version: the picture size, then the title with edition and part.
            var film = FilmName.Parse(path);
            season = 0;
            episode = film.Part;
            var resolution = FilmName.Resolution(probe.Width, probe.Height);
            code = resolution.Length > 0 ? resolution : Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            title = film.Display;
        }
        else
        {
            var name = EpisodeName.Parse(path);
            season = name.Season ?? 0;
            episode = name.Episode;
            code = name.Code.Length > 0 ? name.Code : Path.GetFileNameWithoutExtension(path);
            title = name.Title;
        }

        return new EpisodeRecord(
            path,
            season,
            episode,
            code,
            title,
            stamp.Size,
            probe.DurationSeconds,
            probe.FrameRate,
            probe.VideoCodec,
            probe.IsEligible,
            probe.SkipMessage,
            stamp.LastWriteUtc,
            probe.Width,
            probe.Height,
            probe.IsHdr);
    }

    private async Task<CachedProbe> ProbeAsync(string path, FileStamp stamp, CancellationToken cancellationToken)
    {
        var info = await _probe.ProbeAsync(path, cancellationToken).ConfigureAwait(false) with { FileName = path };
        var eligibility = Eligibility.Evaluate(info);
        var video = info.VideoStreams.FirstOrDefault();
        return new CachedProbe(
            stamp.Size,
            stamp.LastWriteUtc,
            (video?.CodecName ?? "").ToLowerInvariant(),
            eligibility.IsEligible,
            eligibility.IsEligible ? "" : eligibility.Message,
            info.DurationSeconds,
            video?.FrameRate,
            video?.Width,
            video?.Height,
            video is null ? null : video.IsHdr);
    }
}
