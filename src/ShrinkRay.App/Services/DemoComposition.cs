using System.Collections.Concurrent;
using ShrinkRay.Core.Encode;
using ShrinkRay.Core.Library;
using ShrinkRay.Core.Media;
using ShrinkRay.Core.Pipeline;
using ShrinkRay.Core.Processes;
using ShrinkRay.Core.Settings;
using ShrinkRay.Core.Swap;
using ShrinkRay.Theme;

namespace ShrinkRay.App.Services;

/// <summary>
/// The deck wired for a demo (<c>--demo</c>): a made-up library of shows ripped from Blu-ray, held
/// in memory under <see cref="Root"/>, a shelf of films under <see cref="FilmRoot"/>, and an episode runner that plays each step's progress on a
/// short clock and reports a replace. The names are the Blender open movies, so a recording can be
/// posted; the episodes, sizes and running times are made up. Nothing is read from or written to disk, no tool runs and no
/// setting, preference, journal or ledger is saved, so it can run beside a real copy.
/// </summary>
public static class DemoComposition
{
    /// <summary>The demo library's root. No drive is touched, so the letter only has to look right.</summary>
    public const string Root = @"T:\TV";

    /// <summary>The demo film library's root, in memory like the TV one.</summary>
    public const string FilmRoot = @"T:\Films";

    public const string Scratch = @"C:\ShrinkRay\Scratch";

    /// <summary>The show the deck opens on.</summary>
    public const string FirstShow = "Sintel (2010)";

    private const long Gigabyte = 1_000_000_000;

    /// <summary>
    /// One show of the demo library: its folder, its seasons' episode titles, what an episode is like,
    /// and how many of its first seasons an earlier night already shrank.
    /// </summary>
    internal sealed record DemoShow(string Folder, string[][] Seasons, double Gigabytes, double Minutes, double Ratio, int DoneSeasons = 0)
    {
        /// <summary>True when some season is still H.264, so the library lists the show.</summary>
        public bool HasWorkLeft => DoneSeasons < Seasons.Length;
    }

    internal static readonly DemoShow[] Shows =
    [
        new("Sintel (2010)",
            [["The Snow", "Scales", "Rooftops", "The Market", "Taken", "The Long Road", "Bamboo", "The Shaman", "The Cave", "Home"]],
            6.8, 64, 0.37),
        new("Caminandes (2013)",
            [
                ["Llama Drama", "Gran Dillama", "Llamigos", "The Fence", "Berries", "Cold Feet", "The Penguin"],
                ["Open Road", "High Plains", "Wind", "The Crossing", "Snowed In", "Downhill", "The Herd", "Thirst", "Night Bus", "Salt Flat", "Detour", "The Gate", "Patagonia"],
            ],
            4.3, 47, 0.41, DoneSeasons: 1),
        new("Cosmos Laundromat (2015)",
            [["First Cycle", "The Island", "Victor", "The Rope", "Color Wash", "Spin", "The Jungle", "Lost Sock", "Delicates", "Rinse", "Static", "Tumble Dry", "Last Coin", "Fold"]],
            3.9, 44, 0.44),
        new("Spring (2019)",
            [["The Shepherd", "The Dog", "Frost", "The Staff", "Ancient Ones", "First Green"]],
            7.6, 50, 0.52),
        new("Sprite Fright (2021)",
            [["The Bus", "Into the Woods", "Mushrooms", "Litter", "Campfire", "The Sprites", "Slugs", "Headphones", "Run", "The Hollow", "Dusk", "Lights Out", "Morning"]],
            4.6, 58, 0.38),
        new("Tears of Steel (2012)",
            [["The Bridge", "Forty Years Later", "The Old Church", "Memory", "Steel"]],
            2.4, 65, 0.43, DoneSeasons: 1),
    ];

    /// <summary>
    /// One film of the demo shelf: its folder, its versions as picture size and codec, and how long
    /// it runs. A 4K HEVC version is listed but already small; the 1080p H.264 rips have work to do.
    /// </summary>
    internal sealed record DemoFilm(string Folder, (string Label, int Width, int Height, string Codec, bool Hdr, double Gigabytes)[] Versions, double Minutes, double Ratio)
    {
        public bool HasWorkLeft => Versions.Any(v => v.Codec == "h264");
    }

    internal static readonly DemoFilm[] Films =
    [
        new("Agent 327 (2017)", [("2160p", 3840, 2160, "hevc", true, 58), ("1080p", 1920, 1080, "h264", false, 28)], 117, 0.34),
        new("Big Buck Bunny (2008)", [("1080p", 1920, 800, "h264", false, 31)], 117, 0.36),
        new("Charge (2022)", [("2160p", 3840, 1600, "hevc", true, 61)], 155, 0.4),
        new("Coffee Run (2020)", [("1080p", 1920, 1080, "h264", false, 36)], 170, 0.33),
        new("Elephants Dream (2006)", [("1080p", 1920, 800, "h264", false, 33)], 138, 0.39),
        new("Glass Half (2015)", [("2160p", 3840, 2160, "hevc", true, 52)], 136, 0.4),
        new("Hero (2018)", [("1080p", 1920, 800, "h264", false, 27)], 157, 0.31),
    ];

    public static ShrinkRaySettings Settings() => new()
    {
        LibraryRoot = Root,
        FilmLibraryRoot = FilmRoot,
        ScratchFolder = Scratch,
        FirstRunCompleted = true,
    };

    /// <param name="timeScale">Stretches the runner's clock: 1 runs an episode in about twelve seconds; tests pass less. Above 1 the deck's clock slows to match, so time left still reads right.</param>
    /// <param name="applyTheme">Applies a palette. Null uses <see cref="ThemeManager.Apply"/>; tests have no window to theme.</param>
    public static DeckServices Create(Action<Action> dispatch, double timeScale = 1, Action<Phosphor, Chassis>? applyTheme = null)
    {
        var disk = new DemoDisk();
        var probe = new DemoProbe();
        var sizes = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var ledger = new ShrinkLedger();
        var gate = new DemoGate();
        var ratios = new ConcurrentDictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var started = DateTimeOffset.Now.AddDays(-9);
        var opened = DateTime.Now;

        foreach (var show in Shows)
        {
            for (var s = 0; s < show.Seasons.Length; s++)
            {
                for (var e = 0; e < show.Seasons[s].Length; e++)
                {
                    var path = EpisodePath(show.Folder, s + 1, e + 1, show.Seasons[s][e]);
                    var wobble = Wobble(path);
                    var size = (long)(show.Gigabytes * Gigabyte * (1 + (0.14 * wobble)));
                    var ratio = Math.Clamp(show.Ratio + (0.035 * Wobble(path + "#")), 0.2, 0.8);
                    var seconds = show.Minutes * 60 * (1 + (0.08 * wobble));
                    ratios[path] = ratio;
                    var done = s < show.DoneSeasons;
                    if (done)
                    {
                        // Done on an earlier night: the ledger remembers what it was.
                        var original = (long)(size / ratio);
                        ledger.Record(new LedgerEntry(path, original, size, ShrinkRaySettings.DefaultCq, started.AddHours(e)));
                    }

                    disk.AddFile(path, size);
                    probe.Results[path] = Probe(path, seconds, done ? "hevc" : "h264");
                }
            }
        }

        foreach (var film in Films)
        {
            foreach (var version in film.Versions)
            {
                var path = FilmPath(film.Folder, film.Versions.Length > 1 ? version.Label : null);
                var size = (long)(version.Gigabytes * Gigabyte);
                ratios[path] = film.Ratio;
                disk.AddFile(path, size);
                probe.Results[path] = Probe(path, film.Minutes * 60, version.Codec, version.Width, version.Height, version.Hdr);
            }
        }

        return new DeckServices
        {
            Disk = disk,
            Probe = probe,
            Cache = new ProbeCache(),
            Journal = new SwapJournal(new MemoryJournal()),
            Ledger = ledger,
            Gate = gate,
            Gpu = new DemoGpu(),
            CreateRunner = settings => new DemoRunner(disk, sizes, ratios, gate, timeScale, settings.ScratchFolder),
            Recover = (_, _) => Task.FromResult<IReadOnlyList<RecoveryAction>>([]),
            ApplyTheme = applyTheme ?? ThemeManager.Apply,
            ResolveTool = name => name,
            FileSize = path => sizes.TryGetValue(path, out var size) ? size : disk.Stamp(path)?.Size,
            DirectoryExists = path => disk.DirectoryExists(path) || path.Length <= 3,
            FreeSpace = _ => 3_400 * Gigabyte,
            IsNetworkPath = path => path.StartsWith(Root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(FilmRoot, StringComparison.OrdinalIgnoreCase),
            Now = () => opened + ((DateTime.Now - opened) / Math.Max(1, timeScale)),
            Dispatch = dispatch,
        };
    }

    internal static string EpisodePath(string show, int season, int episode, string title) =>
        $@"{Root}\{show}\Season {season:00}\{show} - S{season:00}E{episode:00} - {Safe(title)}.mkv";

    /// <param name="version">Set when the folder holds more than one version, as Plex names them.</param>
    internal static string FilmPath(string film, string? version) =>
        $@"{FilmRoot}\{film}\{film}{(version is null ? "" : " - " + version)}.mkv";

    private static string Safe(string title) => string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));

    /// <summary>A steady number between -1 and 1 for a name, so each episode keeps its own size on every run.</summary>
    private static double Wobble(string name)
    {
        var hash = 17u;
        foreach (var c in name)
        {
            hash = unchecked((hash * 31) + c);
        }

        return ((hash % 2001) / 1000.0) - 1;
    }

    private static MediaInfo Probe(string path, double seconds, string codec, int width = 1920, int height = 1080, bool hdr = false) => new()
    {
        FileName = path,
        FormatName = "matroska,webm",
        DurationSeconds = seconds,
        Streams =
        [
            new MediaStream { Index = 0, Type = StreamType.Video, CodecName = codec, Width = width, Height = height, FrameRate = 23.976, PixelFormat = "yuv420p", ColorTransfer = hdr ? "smpte2084" : "bt709" },
            new MediaStream { Index = 1, Type = StreamType.Audio, CodecName = "dts", Profile = "DTS-HD MA", Channels = 6, Language = "eng" },
            new MediaStream { Index = 2, Type = StreamType.Audio, CodecName = "ac3", Channels = 6, Language = "eng" },
            new MediaStream { Index = 3, Type = StreamType.Subtitle, CodecName = "hdmv_pgs_subtitle", Language = "eng" },
        ],
    };

    /// <summary>
    /// Plays an episode's steps on a short clock: the probe, the copy to scratch, an encode that
    /// reports a frame rate like a real NVENC run, the checks, the upload and the swap. It changes
    /// nothing but the sizes the deck reads back: the encode's output growing in scratch, which
    /// drives the bitrate bar, and the file's new size afterwards.
    /// </summary>
    internal sealed class DemoRunner(
        DemoDisk disk, ConcurrentDictionary<string, long> sizes, ConcurrentDictionary<string, double> ratios, DemoGate gate, double timeScale,
        string scratchFolder)
        : IEpisodeRunner
    {
        private const int Tick = 100;

        public async Task<PipelineResult> RunAsync(string sourcePath, IProgress<EpisodeProgress>? progress, CancellationToken cancellationToken)
        {
            var size = disk.Stamp(sourcePath)?.Size ?? Gigabyte;
            progress?.Report(new EpisodeProgress(EpisodePhase.Probing));
            await WaitAsync(500, cancellationToken);

            await TransferAsync(EpisodePhase.Copying, size, 1500, progress, cancellationToken);

            var newSize = (long)(size * ratios.GetValueOrDefault(sourcePath, 0.45));
            var encoded = Path.Combine(EpisodePipeline.WorkFolder(scratchFolder, sourcePath), "encoded" + Path.GetExtension(sourcePath));
            var steps = Steps(7000);
            for (var i = 0; i <= steps; i++)
            {
                var percent = 100.0 * i / steps;
                sizes[encoded] = (long)(newSize * percent / 100);
                var fps = 310 + (22 * Math.Sin(i / 6.0)) + (6 * Math.Sin(i * 1.7));
                progress?.Report(new EpisodeProgress(EpisodePhase.Encoding, new EncodeProgress(1, 1, percent, fps, 305, null)));
                await WaitAsync(7000 / steps, cancellationToken);
            }

            progress?.Report(new EpisodeProgress(EpisodePhase.Verifying));
            await WaitAsync(1200, cancellationToken);

            sizes.TryRemove(encoded, out _);
            await TransferAsync(EpisodePhase.Uploading, newSize, 1300, progress, cancellationToken);

            progress?.Report(new EpisodeProgress(EpisodePhase.Swapping));
            await WaitAsync(400, cancellationToken);
            sizes[sourcePath] = newSize;
            return new PipelineResult(PipelineOutcome.Replaced, "Replaced");
        }

        private async Task TransferAsync(EpisodePhase phase, long total, int ms, IProgress<EpisodeProgress>? progress, CancellationToken ct)
        {
            var steps = Steps(ms);
            for (var i = 0; i <= steps; i++)
            {
                progress?.Report(EpisodeProgress.Transfer(phase, total * i / steps, total));
                await WaitAsync(ms / steps, ct);
            }
        }

        /// <summary>How many reports a step of <paramref name="ms"/> gets: one each tenth of a second, and fewer when the clock is shortened.</summary>
        private int Steps(int ms) => Math.Max(1, (int)(ms * Math.Min(1, timeScale) / Tick));

        /// <summary>Waits out a step, and holds while the deck is paused, as a suspended tool would.</summary>
        private async Task WaitAsync(int ms, CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, ms * timeScale)), ct);
            while (gate.IsPaused)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Tick), ct);
            }
        }
    }

    internal sealed class DemoGate : IProcessGate
    {
        private volatile bool _paused;

        public bool IsPaused => _paused;

        public void Pause() => _paused = true;

        public void Resume() => _paused = false;
    }

    private sealed class DemoGpu : IGpuMonitor
    {
        private readonly Random _random = new(7);

        public Task<string?> NameAsync(CancellationToken cancellationToken) => Task.FromResult<string?>("RTX 4070");

        public Task<double?> EncoderLoadAsync(CancellationToken cancellationToken)
        {
            lock (_random)
            {
                return Task.FromResult<double?>(78 + (_random.NextDouble() * 14));
            }
        }
    }

    internal sealed class DemoDisk : ILibraryDisk
    {
        private static readonly DateTime Written = new(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        private readonly Dictionary<string, long> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);

        public void AddFile(string path, long size)
        {
            _files[path] = size;
            for (var dir = Path.GetDirectoryName(path); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                _folders.Add(dir);
            }
        }

        public bool DirectoryExists(string path) => _folders.Contains(path.TrimEnd('\\'));

        public IEnumerable<string> EnumerateDirectories(string path) =>
            _folders.Where(f => Same(Path.GetDirectoryName(f), path)).Order(StringComparer.OrdinalIgnoreCase).ToList();

        public IEnumerable<string> EnumerateFiles(string path) =>
            _files.Keys.Where(f => Same(Path.GetDirectoryName(f), path)).Order(StringComparer.OrdinalIgnoreCase).ToList();

        public FileStamp? Stamp(string path) => _files.TryGetValue(path, out var size) ? new FileStamp(size, Written) : null;

        private static bool Same(string? folder, string path) =>
            string.Equals(folder, path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class DemoProbe : IMediaProbe
    {
        public ConcurrentDictionary<string, MediaInfo> Results { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<MediaInfo> ProbeAsync(string path, CancellationToken cancellationToken) =>
            Results.TryGetValue(path, out var info)
                ? Task.FromResult(info)
                : Task.FromException<MediaInfo>(new FileNotFoundException("Not in the demo library", path));

        public Task<MediaInfo> DetectClosedCaptionsAsync(string path, MediaInfo info, CancellationToken cancellationToken) =>
            Task.FromResult(info);
    }

    private sealed class MemoryJournal : IJournalStore
    {
        private readonly List<JournalEntry> _entries = [];

        public void Append(JournalEntry entry)
        {
            lock (_entries)
            {
                _entries.Add(entry);
            }
        }

        public IReadOnlyList<JournalEntry> ReadAll()
        {
            lock (_entries)
            {
                return _entries.ToList();
            }
        }
    }
}
