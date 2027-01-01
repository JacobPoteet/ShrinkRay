using System.Collections.ObjectModel;
using System.Globalization;
using ShrinkRay.App.Mvvm;
using ShrinkRay.App.Services;
using ShrinkRay.Core.Diagnostics;
using ShrinkRay.Core.Encode;
using ShrinkRay.Core.Library;
using ShrinkRay.Core.Media;
using ShrinkRay.Core.Pipeline;
using ShrinkRay.Core.Settings;
using ShrinkRay.Core.Swap;
using ShrinkRay.Theme;
using ShrinkRay.Theme.Controls;
using ShrinkRay.Theme.Mechanics;

namespace ShrinkRay.App.ViewModels;

/// <summary>
/// The main deck: monitor A lists candidate shows, double-click or Enter puts one in the deck, and Encode
/// runs its eligible episodes through the engine one at a time.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>How far one press of an encode window key moves its time.</summary>
    public const int WindowStepMinutes = 30;

    /// <summary>The quality knob's detents.</summary>
    public static readonly IReadOnlyList<int> CqDetents = [20, 22, 24, 26, 28, 30];

    /// <summary>Top of the bitrate meter's scale.</summary>
    public const double MaxMbps = 8;

    private static readonly TimeSpan LoadPollInterval = TimeSpan.FromSeconds(2);

    /// <summary>How long the Banked lamp stays lit after a file is replaced.</summary>
    private static readonly TimeSpan BankedHold = TimeSpan.FromSeconds(6);

    /// <summary>Seconds of the episode encoded before the bitrate needle reads; earlier is mostly header.</summary>
    private const double MinBitrateSeconds = 5;

    private readonly DeckServices _s;
    private readonly ShrinkRaySettings _settings;
    private readonly LibraryScanner _scanner;
    private readonly Dictionary<string, ShowScan> _scans = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HiddenReason> _hidden = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TrackViewModel> _tracks = [];
    private readonly string? _defaultScratch;

    private DeckPreferences _prefs;
    private CancellationTokenSource? _scanCts;
    private ShowRowViewModel? _selectedShow;
    private ShowScan? _loaded;

    // While another show is browsed during a run, the track list reads these instead of _tracks.
    private ShowScan? _browsed;
    private List<TrackViewModel>? _browseTracks;
    private int _selectedSeason;
    private int _cqIndex;

    private EncodeQueue? _queue;
    private ShrinkRaySettings? _runSettings;
    private TimeLeftEstimator? _estimator;
    private int _runCq;
    private TrackViewModel? _current;
    /// <summary>How far through the encode the current episode is, 0 to 1. The reels follow it.</summary>
    private double _progress;

    /// <summary>How far through the whole current episode, 0 to 1. It only moves forward.</summary>
    private double _overall;

    /// <summary>How far through the current step, 0 to 1.</summary>
    private double _step;

    private EpisodeEstimate? _timing;
    private PhaseMeter? _meter;
    private PhaseRates _rates = new();
    private double? _fps;
    private EpisodePhase _phase;

    private TrackViewModel? _banked;
    private DateTime _bankedFrom;
    private DateTime _holdUntil;
    private bool _holding;
    private DateTime _bankedUntil;
    private int _bankedCount;

    private double _bitrate;
    private double _encoderLoad;
    private DateTime _lastLoadPoll = DateTime.MinValue;
    private bool _loadPollBusy;

    private bool _isRecovering;
    private bool _isScanning;
    private string _scanStatus = "";
    private int _recoveryReviews;
    private bool _recoveryFailed;
    private List<(string Name, string Detail)> _attention = [];
    private string _notice = "";
    private bool _isSettingsOpen;
    private string? _gpuName;
    private bool _gpuChecked;

    /// <param name="defaultScratch">The scratch folder to use when settings name none.</param>
    public MainViewModel(DeckServices services, ShrinkRaySettings settings, DeckPreferences preferences, string? defaultScratch = null)
    {
        _s = services;
        _settings = settings;
        _prefs = preferences;
        _defaultScratch = defaultScratch;
        _rates = services.Rates;
        _showQueue = new ShowQueue(preferences.Queue);
        _scanner = new LibraryScanner(services.Disk, services.Probe, services.Cache, onUnreadable: ex => services.Report(Fault.FromScan(ex)));

        EncodeCommand = new RelayCommand(Encode, () => (_loaded is not null && !_isRecovering && !IsDeckHeld) || IsEncoding);
        PauseCommand = new RelayCommand(TogglePause);
        StopCommand = new RelayCommand(Stop);
        SkipCommand = new RelayCommand(Skip);
        BackToRunCommand = new RelayCommand(BackToRun);
        ToggleQueueCommand = new RelayCommand(() => { if (ShownShow is { } show) { ToggleQueued(show.Key); } }, () => CanQueueShown);
        ChooseLibraryCommand = new RelayCommand(ChooseLibrary, () => !IsEncoding);
        ChooseFilmLibraryCommand = new RelayCommand(ChooseFilmLibrary, () => !IsEncoding);
        ClearFilmLibraryCommand = new RelayCommand(() => SetFilmLibraryRoot(""), () => !IsEncoding && _settings.HasFilmLibrary);
        ChooseScratchCommand = new RelayCommand(ChooseScratch, () => !IsEncoding);
        OpenSettingsCommand = new RelayCommand(() => IsSettingsOpen = true, () => !IsDeckHeld);
        CloseSettingsCommand = new RelayCommand(() => IsSettingsOpen = false);
        RescanCommand = new RelayCommand(() => _ = ScanLibraryAsync(_loaded?.Key), () => !IsEncoding && !_isRecovering && !IsDeckHeld);
        WindowStartEarlierCommand = new RelayCommand(() => StepWindow(start: true, -1), () => !IsEncoding);
        WindowStartLaterCommand = new RelayCommand(() => StepWindow(start: true, 1), () => !IsEncoding);
        WindowEndEarlierCommand = new RelayCommand(() => StepWindow(start: false, -1), () => !IsEncoding);
        WindowEndLaterCommand = new RelayCommand(() => StepWindow(start: false, 1), () => !IsEncoding);
        CreateCloseCommands();
        CreateStopCommands();
        CreateFirstRunCommands();
        CreateLibraryCommands();
        OpenLogCommand = new RelayCommand(() => _s.OpenLog());
        LearnSizes();

        SystemLamps = [GpuLamp, HandBrakeLamp, FfmpegLamp, LibraryLamp, ScratchLamp];
        _cqIndex = NearestDetent(_settings.Cq);
        for (var i = 0; i < CqDetents.Count; i++)
        {
            CqChips.Add(new CqChipViewModel(i, CqDetents[i], i == RecommendedCqIndex, index => CqIndex = index));
        }

        RefreshAll();
    }

    // ---- Commands ----

    public RelayCommand EncodeCommand { get; }

    public RelayCommand PauseCommand { get; }

    public RelayCommand StopCommand { get; }

    public RelayCommand SkipCommand { get; }

    /// <summary>Leaves the browsed show and shows the one that is encoding.</summary>
    public RelayCommand BackToRunCommand { get; }

    public RelayCommand ChooseLibraryCommand { get; }

    public RelayCommand ChooseFilmLibraryCommand { get; }

    /// <summary>Forgets the film library. Its files stay as they are.</summary>
    public RelayCommand ClearFilmLibraryCommand { get; }

    public RelayCommand ChooseScratchCommand { get; }

    public RelayCommand OpenSettingsCommand { get; }

    public RelayCommand CloseSettingsCommand { get; }

    public RelayCommand RescanCommand { get; }

    public RelayCommand OpenLogCommand { get; }

    public RelayCommand WindowStartEarlierCommand { get; }

    public RelayCommand WindowStartLaterCommand { get; }

    public RelayCommand WindowEndEarlierCommand { get; }

    public RelayCommand WindowEndLaterCommand { get; }

    /// <summary>The run started by the last Encode press. Tests await it.</summary>
    public Task CurrentRun { get; private set; } = Task.CompletedTask;

    // ---- Header ----

    // The per-tool lamps no longer sit in the header: the run lamp names a problem when there is
    // one, and the service panel's System row lists every tool.
    public LampViewModel GpuLamp { get; } = new("NVENC");

    public LampViewModel HandBrakeLamp { get; } = new("HandBrakeCLI");

    public LampViewModel FfmpegLamp { get; } = new("ffmpeg");

    public LampViewModel LibraryLamp { get; } = new("Library");

    public LampViewModel ScratchLamp { get; } = new("Scratch");

    public ObservableCollection<LampViewModel> SystemLamps { get; }

    /// <summary>What the deck is doing, as a lamp and a word: Ready, Encoding, Paused or Needs attention.</summary>
    public LampViewModel RunLamp { get; } = new("Idle");

    /// <summary>What is wrong when the run lamp says so, one line per problem. Empty when nothing is.</summary>
    public string AttentionDetail => string.Join("\n", _attention.Select(a => a.Detail));

    // ---- Monitor A ----

    public ObservableCollection<ShowRowViewModel> Shows { get; } = [];

    /// <summary>
    /// The show under the cursor. Picking another one while the deck is idle loads it. During an
    /// encode the deck keeps its show on the tape, and the other show opens in the track list for
    /// viewing only.
    /// </summary>
    public ShowRowViewModel? SelectedShow
    {
        get => _selectedShow;
        set
        {
            if (IsEncoding && value is not null)
            {
                if (Set(ref _selectedShow, value))
                {
                    if (value.IsLoaded)
                    {
                        EndBrowse();
                    }
                    else
                    {
                        Browse(value);
                    }
                }

                return;
            }

            if (Set(ref _selectedShow, value) && value is { IsLoaded: false } && !IsEncoding)
            {
                LoadShow(value.Scan);
            }
        }
    }

    /// <summary>The track list shows another show than the one on the tape. Viewing only: nothing of the run touches it.</summary>
    public bool IsBrowsing => _browsed is not null;

    /// <summary>The track list's heading: the browsed show's name, else Tracks.</summary>
    public string TracksHeading => _browsed?.Name ?? "Tracks";

    /// <summary>The back key's text while browsing, naming the show that is encoding.</summary>
    public string BackText => IsBrowsing ? $"Back to {_loaded?.Name}" : "";

    /// <summary>The library's tooltip: its folder, and how many shows are hidden because there is nothing to do.</summary>
    public string LibraryTooltip
    {
        get
        {
            var hidden = _hidden.Where(h => ShowScan.ParseKey(h.Key).Kind == LibraryMode).Select(h => h.Value).ToList();
            var shrunk = hidden.Count(h => h == HiddenReason.Shrunk);
            var hevc = hidden.Count(h => h == HiddenReason.Hevc);
            var other = hidden.Count(h => h == HiddenReason.Other);
            var parts = new List<string>();
            if (shrunk > 0)
            {
                parts.Add($"{shrunk} already shrunk");
            }

            if (hevc > 0)
            {
                parts.Add($"{hevc} already HEVC");
            }

            if (other > 0)
            {
                parts.Add($"{other} done");
            }

            var lines = new List<string>
            {
                string.IsNullOrWhiteSpace(ModeRoot) ? (IsFilmMode ? "No film library chosen" : "No library chosen") : ModeRoot,
                $"{ModeRows} to shrink",
            };
            if (parts.Count > 0)
            {
                lines.Add("Hidden: " + string.Join(", ", parts));
            }

            return string.Join("\n", lines);
        }
    }

    /// <summary>A line on the monitor for empty states and scans, shown only when there is something to say.</summary>
    public string MonitorMessage
    {
        get
        {
            if (_isRecovering)
            {
                return "RECOVERY CHECK...";
            }

            if (_flow.IsCard)
            {
                // Setup's cards ask and explain, so the monitor only reports a scan.
                return _isScanning ? _scanStatus : "";
            }

            if (string.IsNullOrWhiteSpace(ModeRoot))
            {
                return IsFilmMode ? "NO FILM LIBRARY" : "NO LIBRARY. OPEN SETUP";
            }

            if (!_s.DirectoryExists(ModeRoot))
            {
                return IsFilmMode ? "FILM LIBRARY NOT FOUND" : "LIBRARY NOT FOUND";
            }

            if (_isScanning)
            {
                return _scanStatus;
            }

            if (ModeRows == 0)
            {
                return "NOTHING LEFT TO SHRINK";
            }

            return VisibleShows.Count == 0 ? (IsFilmMode ? "NO FILM MATCHES" : "NO SHOW MATCHES") : "";
        }
    }

    /// <summary>
    /// The latest failure in the deck's show, as monitor A prints it: the episode and why. It
    /// clears once that episode runs again. Empty when nothing failed.
    /// </summary>
    public string LastFailureText => LastFailed is { } t ? $"LAST FAIL {t.Code} · {t.Detail}".ToUpperInvariant() : "";

    /// <summary>The same failure in full, for the line's tooltip.</summary>
    public string LastFailureDetail => LastFailed is { } t ? $"{t.Code}: {t.Detail}" : "";

    /// <summary>Three lines about a show, for its row's tooltip.</summary>
    private string DetailFor(ShowRowViewModel row)
    {
        var s = row.Summary;
        var cq = CqOf(row.Scan);
        var ratio = RatioFor(row.Key, cq);
        var eta = TimeSpan.FromSeconds(EpisodeEstimate.For(s.QueueableFrames, s.QueueableBytes,
            _settings.ReplaceOriginals ? (long)(s.QueueableBytes * ratio) : 0, _rates).TotalSeconds);
        var own = _sizes.EpisodesBehind(row.Key);
        var basis = own == 0 ? "" : row.Kind == LibraryKind.Film ? $", going by {own} of its files" : $", going by {own} of its episodes";
        var seasons = s.SeasonCount == 1 ? "1 season" : $"{s.SeasonCount} seasons";
        var first = row.Kind == LibraryKind.Film
            ? (s.EpisodeCount == 1 ? "1 file" : $"{s.EpisodeCount} files") + (FilmSpecFor(row.Scan) is { Length: > 0 } spec ? ", " + spec : "")
            : $"{seasons}, {s.EpisodeCount} episodes";
        return $"{first}\n"
            + $"{s.CodecLabel}, {s.QueueableCount} to do, {Format.Duration(eta).ToLowerInvariant()}\n"
            + $"Saves about {Format.WholeGigabytes(s.ProjectedSavingsAt(ratio))} of {Format.WholeGigabytes(s.TotalBytes)} GB at CQ {cq}{basis}";
    }

    // ---- Deck ----

    public bool IsTapeLoaded => _loaded is not null;

    public string LoadedName => _loaded?.Name ?? "";

    public string LabelTitle => _loaded?.Name.ToUpperInvariant() ?? "";

    /// <summary>The label's episode code, which stays put, such as <c>S01E04</c>.</summary>
    public string LabelEpisode
    {
        get
        {
            var track = _current ?? NextQueued;
            if (track is null)
            {
                return _loaded is null ? "" : _loaded.IsFilm ? "All versions handled" : "All episodes handled";
            }

            return track.Code;
        }
    }

    /// <summary>The title beside the code. The label scrolls it when it is too long.</summary>
    public string LabelEpisodeTitle
    {
        get
        {
            var title = (_current ?? NextQueued)?.Title ?? "";

            // A film's version title repeats the film's name, so the label keeps only its edition or part.
            if (_loaded is { IsFilm: true } film && title.StartsWith(film.Name, StringComparison.OrdinalIgnoreCase))
            {
                title = title[film.Name.Length..].TrimStart(' ', '·');
            }

            return title;
        }
    }

    /// <summary>The codec under the source reel, such as <c>H.264</c>.</summary>
    public string SourceCaption
    {
        get
        {
            var track = _current ?? NextQueued;
            return track is null ? "" : ShowSummary.CodecName(track.Record.VideoCodec);
        }
    }

    /// <summary>What the source reel's tooltip adds: how much of the file is left to read.</summary>
    public string SourceDetail
    {
        get
        {
            var track = _current ?? NextQueued;
            if (track is null)
            {
                return "";
            }

            var left = _current is null ? track.OriginalBytes : (long)(track.OriginalBytes * (1 - _progress));
            return $"Source, {Format.Gigabytes(left)} GB{(_current is null ? "" : " left")}";
        }
    }

    /// <summary>The codec under the output reel.</summary>
    public string OutputCaption => _loaded is null ? "" : "HEVC";

    public string OutputDetail => _current is null
        ? "Output, HEVC 10-bit"
        : $"Output, HEVC 10-bit, {Format.Gigabytes((long)(_current.OriginalBytes * Ratio * _progress))} GB so far";

    /// <summary>Source reel fill, 0 to 1: full before an encode, empty at the end.</summary>
    public double SourcePack => _current is not null ? 1 - _progress : NextQueued is not null ? 1 : 0;

    /// <summary>Output reel fill: it grows to the expected ratio, so it ends smaller.</summary>
    public double OutputPack => _current is not null ? _progress * Ratio : 0;

    public bool IsSpinning => _current is not null && _queue?.State == QueueState.Running;

    public string DeckAutomationName => _current is null
        ? (_loaded is null ? "Deck empty" : $"{_loaded.Name} loaded, idle")
        : $"{Phase} {_loaded?.Name} {_current.Code}, {Math.Floor(_overall * 100)} percent";

    // ---- Readouts ----

    public string EpisodeDigits => _current is { } c && c.Record.Episode is not null && _loaded is { IsFilm: false } ? c.Code : "------";

    public string TapeTimeDigits => Format.TapeTime(_progress * (_current?.Record.DurationSeconds ?? 0)).PadLeft(5);

    public string TapeTotalText => _current?.Record.DurationSeconds is { } d ? "/ " + Format.TapeTime(d) : "/ --:--";

    /// <summary>What the current episode is going through, as the pipeline reports it.</summary>
    public string Phase => _current is null ? "" : PhaseWord(_phase);

    public string FpsDigits => IsSpinning && _fps is { } f && _phase == EpisodePhase.Encoding
        ? Math.Min(999, Math.Round(f)).ToString("0", CultureInfo.InvariantCulture).PadLeft(3)
        : "  0";

    /// <summary>
    /// The whole episode as one count in whole percents: copy, encode, check and upload. It reads 100
    /// while the cassette plays the wind for the file just replaced, and is dark with no episode running.
    /// </summary>
    public string PercentDigits => _holding
        ? "100"
        : _current is null
            ? "   "
            : Math.Min(99, Math.Floor(_overall * 100)).ToString("0", CultureInfo.InvariantCulture).PadLeft(3);

    /// <summary>
    /// True while the deck holds on the file just replaced, for as long as the cassette's wind plays.
    /// The engine has moved on; the readouts and the next row wait and then switch over together.
    /// </summary>
    public bool IsHoldingPayoff => _holding;

    /// <summary>The episode counter's tooltip: which episode and step, and the speed and tape time the counter left off.</summary>
    public string EpisodeDetail => _current is null
        ? $"Percent of the current {ItemWord}"
        : $"{(_loaded?.IsFilm == true ? _current.Code : EpisodeDigits)}, {StepText}, {FpsDigits.Trim()} frames per second, {TapeTimeDigits.Trim()} {TapeTotalText}";

    private string StepText => _phase is EpisodePhase.Copying or EpisodePhase.Encoding or EpisodePhase.Verifying or EpisodePhase.Uploading
        ? $"{Phase.ToLowerInvariant()} {Math.Floor(_step * 100)}%"
        : Phase.ToLowerInvariant();

    public string EpisodeCounterName => _holding
        ? $"{ProgressPlate} done"
        : _current is null ? $"No {ItemWord} running" : $"{ProgressPlate} {PercentDigits.Trim()} percent";

    /// <summary>The LED bar under the episode counter: the same 0 to 1 the percent reads.</summary>
    public double EpisodeFraction => _holding ? 1 : _overall;

    /// <summary>The lamp on the tape path's encoder head, lit while NVENC is working.</summary>
    public LampState HeadLamp => IsSpinning && _phase == EpisodePhase.Encoding ? LampState.Active : LampState.Off;

    /// <summary>Whole hours left for the whole show; the deck prints H after them. Dashes before a show is loaded.</summary>
    public string ShowLeftHourDigits => _loaded is null ? "--" : (ShowLeftMinutes / 60).ToString(CultureInfo.InvariantCulture).PadLeft(2);

    /// <summary>The minutes past those hours; the deck prints M after them.</summary>
    public string ShowLeftMinuteDigits => _loaded is null ? "--" : (ShowLeftMinutes % 60).ToString("00", CultureInfo.InvariantCulture);

    public string ShowLeftDetail => _loaded is null
        ? (IsFilmMode ? "Time left for the film" : "Time left for the whole show")
        : $"About {Format.Duration(TimeLeft).ToLowerInvariant()} left for {_tracks.Count(t => t.IsQueueable || t.Kind == TrackKind.Encoding)} {(_loaded.IsFilm ? "files" : "episodes")}, copying and checking included, encoding at {Math.Round(SpeedFps)} frames per second"
            + (HasQueue ? $". Then {QueueCount} queued, about {Format.Duration(QueueTime).ToLowerInvariant()}" : "");

    /// <summary>When the show should finish, by the clock, such as <c>DONE ~3:40 AM</c>. Only while encoding.</summary>
    public string FinishText => !IsEncoding || ShowLeftMinutes <= 0
        ? ""
        : "Done ~" + (_s.Now() + TimeLeft).ToString("h:mm tt", CultureInfo.InvariantCulture);

    public string ShowLeftName => _loaded is null
        ? $"{(IsFilmMode ? "Film" : "Show")} time left, none"
        : $"{(_loaded.IsFilm ? "Film" : "Show")} time left, {Format.Duration(TimeLeft).ToLowerInvariant()}";

    // ---- Payoff ----

    /// <summary>A file was replaced moments ago.</summary>
    public bool IsBanked => _banked is not null;

    /// <summary>
    /// The Banked lamp lights with the totals' roll, after the cassette's count and the row's stamp,
    /// so the payoff reads in order rather than all at once.
    /// </summary>
    public bool IsBankedLit => IsBanked && _s.Now() >= _bankedFrom;

    public LampState BankedLamp => IsBankedLit ? LampState.Ok : LampState.Off;

    /// <summary>Asks the show's saved counter to tick up from what it read before the last replace.</summary>
    /// <summary>The cassette's shrink wind for the file just replaced. Each replace asks for a new one.</summary>
    public TapeWind? Wind { get; private set; }

    public CounterRoll? SavedRoll { get; private set; }

    /// <summary>The same for the all-time counter.</summary>
    public CounterRoll? LifetimeSavedRoll { get; private set; }

    // ---- Transport ----

    public bool IsEncoding => _queue is not null;

    public bool IsPaused => _queue?.State == QueueState.Paused;

    public LampState EncodeLamp => IsEncoding && !IsPaused ? LampState.Red : LampState.Off;

    public bool EncodeLampBlink => IsSpinning;

    // ---- Instruments ----

    public double BitrateMbps
    {
        get => _bitrate;
        private set => Set(ref _bitrate, value);
    }

    public double EncoderLoad
    {
        get => _encoderLoad;
        private set => Set(ref _encoderLoad, value);
    }


    /// <summary>The Quality row's choices in the service panel, one per detent.</summary>
    public ObservableCollection<CqChipViewModel> CqChips { get; } = [];

    /// <summary>
    /// The chosen detent. Picking one saves a CQ override for the show in the deck, or during a
    /// run for the browsed show, which takes it when its turn comes.
    /// </summary>
    public int CqIndex
    {
        get => _cqIndex;
        set
        {
            value = Math.Clamp(value, 0, CqDetents.Count - 1);
            if (!Set(ref _cqIndex, value))
            {
                return;
            }

            if (CanEditQuality && QualityShow is { } show)
            {
                var cq = CqDetents[value];
                var overrides = _settings.OverridesFor(show.Kind);
                if (cq == _settings.DefaultCqFor(show.Kind))
                {
                    overrides.Remove(show.Name);
                }
                else
                {
                    overrides[show.Name] = cq;
                }

                Save();
            }

            RefreshDeck();
            RefreshCqChips();
            RefreshShowDetails();
            RefreshQueue();
        }
    }

    public int Cq => CqDetents[_cqIndex];

    /// <summary>
    /// The Quality row can change for a show in the deck while nothing runs, and during a run for
    /// another show being browsed. The show being encoded keeps the quality it started with.
    /// </summary>
    public bool CanEditQuality => QualityShow is not null && (!IsEncoding || IsBrowsing);

    /// <summary>
    /// The show or film the Quality row sets: the one shown, while it belongs to the library on the
    /// TV and Film switch. A film on the tape with TV picked leaves the row on the TV default.
    /// </summary>
    private ShowScan? QualityShow => ShownShow is { } show && show.Kind == LibraryMode ? show : null;

    /// <summary>
    /// The detent marked as recommended: the default CQ of the library on the switch, which items
    /// without an override use. Choosing it clears the item's override. Out of the box that is
    /// 28 for TV and 26 for films.
    /// </summary>
    public int RecommendedCqIndex => NearestDetent(_settings.DefaultCqFor(LibraryMode));

    /// <summary>True when the show the Quality row sets has its own CQ rather than the default.</summary>
    public bool HasCqOverride => QualityShow is { } show && _settings.OverridesFor(show.Kind).ContainsKey(show.Name);

    public string EstimateText => $"Est −{Format.Percent(1 - RatioFor(QualityShow?.Key, Cq))} per {(IsFilmMode ? "file" : "ep")}";

    /// <summary>The line under the Quality chips: which show they set, and what that saves.</summary>
    public string CqCaption => QualityShow is { } show
        ? $"{show.Name} · {EstimateText}"
        : IsFilmMode ? "Pick a film to set its quality" : "Pick a show to set its quality";

    // ---- J-card ----

    public ObservableCollection<SeasonChipViewModel> Seasons { get; } = [];

    public ObservableCollection<TrackViewModel> Tracks { get; } = [];

    public int SelectedSeason => _selectedSeason;

    // ---- Encode window ----

    /// <summary>The window's opening time, as the service panel's readout shows it.</summary>
    public string WindowStartText => _settings.EncodeWindowStart.ToString("HH:mm", CultureInfo.InvariantCulture);

    public string WindowEndText => _settings.EncodeWindowEnd.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// Moves a time to the next or previous <see cref="WindowStepMinutes"/> mark, wrapping at
    /// midnight. A time between marks, such as one typed into settings.json, lands on a mark.
    /// </summary>
    /// <param name="direction">1 for later, -1 for earlier.</param>
    public static TimeOnly StepTime(TimeOnly time, int direction)
    {
        const int day = 24 * 60;
        var minutes = (time.Hour * 60) + time.Minute;
        var mark = minutes / WindowStepMinutes * WindowStepMinutes;
        var next = direction > 0 ? mark + WindowStepMinutes
            : mark == minutes && time.Second == 0 ? mark - WindowStepMinutes
            : mark;
        next = ((next % day) + day) % day;
        return new TimeOnly(next / 60, next % 60);
    }

    // ---- Footer ----

    /// <summary>Bytes saved across every show ShrinkRay has shrunk, from the ledger.</summary>
    public long LifetimeSavedBytes => _s.Ledger.TotalSaved();

    /// <summary>Gigabytes to 999.9 GB, then terabytes, so five digits always hold it.</summary>
    public string LifetimeSavedUnit => Format.ToGigabytes(LifetimeSavedBytes) >= 999.95 ? "TB" : "GB";

    public string LifetimeSavedDigits
    {
        get
        {
            var gb = Format.ToGigabytes(LifetimeSavedBytes);
            var text = LifetimeSavedUnit == "TB"
                ? Math.Min(99.99, gb / 1000).ToString("0.00", CultureInfo.InvariantCulture)
                : gb.ToString("0.0", CultureInfo.InvariantCulture);
            return text.PadLeft(5);
        }
    }

    public string LifetimeSavedName => $"{LifetimeSavedDigits.Trim()} {(LifetimeSavedUnit == "TB" ? "terabytes" : "gigabytes")} saved all time";

    public double SavedGigabytes => Format.ToGigabytes(_tracks.Sum(t => t.SavedBytes));

    public string SavedDigits => Math.Min(999.9, SavedGigabytes).ToString("0.0", CultureInfo.InvariantCulture).PadLeft(5);

    /// <summary>The before and after bar's fill: the size after over the size before.</summary>
    public double AfterFraction
    {
        get
        {
            var before = _tracks.Sum(t => t.OriginalBytes);
            return before > 0 ? (double)_tracks.Sum(After) / before : 0;
        }
    }

    /// <summary>The bar's caption before the arrow: what the show weighs now, such as <c>22 GB</c>.</summary>
    public string SizeBeforeText => _loaded is null || _tracks.Count == 0 ? "" : Format.WholeGigabytes(_tracks.Sum(t => t.OriginalBytes)) + " GB";

    /// <summary>
    /// The caption after the arrow, such as <c>~7.8 GB</c>. The tilde marks the size as an estimate
    /// while episodes remain. How many are done is left to the track list's stamps.
    /// </summary>
    public string SizeAfterText
    {
        get
        {
            if (_loaded is null || _tracks.Count == 0)
            {
                return "";
            }

            var after = Format.WholeGigabytes(_tracks.Sum(After));
            var estimate = _tracks.Any(t => t.IsQueueable || t.Kind == TrackKind.Encoding) ? "~" : "";
            return $"{estimate}{after} GB";
        }
    }

    /// <summary>The whole caption, <c>22 GB → ~7.8 GB, 3 of 12 shrunk</c>, for screen readers.</summary>
    public string SizeCaption => SizeBeforeText.Length == 0
        ? ""
        : $"{SizeBeforeText} → {SizeAfterText}, {_tracks.Count(t => t.Kind == TrackKind.Shrunk)} of {_tracks.Count} shrunk";

    // ---- Settings panel ----

    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set => Set(ref _isSettingsOpen, value);
    }

    /// <summary>A sentence for the user: why Encode did nothing, or what could not be saved.</summary>
    public string Notice
    {
        get => _notice;
        private set
        {
            if (Set(ref _notice, value))
            {
                Raise(nameof(MonitorNotice));
            }
        }
    }

    /// <summary>The notice as monitor A prints it.</summary>
    public string MonitorNotice => _notice.ToUpperInvariant();

    public bool ReplaceOriginals
    {
        get => _settings.ReplaceOriginals;
        set
        {
            if (_settings.ReplaceOriginals == value || IsEncoding)
            {
                Raise();
                return;
            }

            _settings.ReplaceOriginals = value;
            Save();
            Raise();
            Reclassify();
        }
    }

    public bool RestoreFonts
    {
        get => _settings.RestoreFonts;
        set
        {
            if (_settings.RestoreFonts == value || IsEncoding)
            {
                Raise();
                return;
            }

            _settings.RestoreFonts = value;
            Save();
            Raise();
        }
    }

    public bool KeepLosslessAudio
    {
        get => _settings.KeepLosslessAudio;
        set
        {
            if (_settings.KeepLosslessAudio == value || IsEncoding)
            {
                Raise();
                return;
            }

            _settings.KeepLosslessAudio = value;
            Save();
            Raise();
        }
    }

    public bool EncodeWindowEnabled
    {
        get => _settings.EncodeWindowEnabled;
        set
        {
            if (_settings.EncodeWindowEnabled == value || IsEncoding)
            {
                Raise();
                return;
            }

            _settings.EncodeWindowEnabled = value;
            Save();
            RefreshWindow();
            Raise();
        }
    }

    public bool CanEditSettings => !IsEncoding;

    public string LibraryRoot => _settings.LibraryRoot;

    public string FilmLibraryRoot => _settings.FilmLibraryRoot;

    /// <summary>True once a film library is set. Monitor A's TV and Film switch shows only then.</summary>
    public bool HasFilmLibrary => _settings.HasFilmLibrary;

    /// <summary>The service panel's film library line.</summary>
    public string FilmLibraryText => _settings.HasFilmLibrary ? _settings.FilmLibraryRoot : "Not set";

    public string ScratchFolder => _settings.ScratchFolder;

    public Phosphor Phosphor => _prefs.Phosphor;

    public Chassis Chassis => _prefs.Chassis;

    public bool PhosphorAmber
    {
        get => _prefs.Phosphor == Phosphor.Amber;
        set => SetPhosphorIf(value, Phosphor.Amber);
    }

    public bool PhosphorGreen
    {
        get => _prefs.Phosphor == Phosphor.Green;
        set => SetPhosphorIf(value, Phosphor.Green);
    }

    public bool PhosphorIce
    {
        get => _prefs.Phosphor == Phosphor.Ice;
        set => SetPhosphorIf(value, Phosphor.Ice);
    }

    public bool ChassisBeige
    {
        get => _prefs.Chassis == Chassis.Beige;
        set => SetChassisIf(value, Chassis.Beige);
    }

    public bool ChassisGraphite
    {
        get => _prefs.Chassis == Chassis.Graphite;
        set => SetChassisIf(value, Chassis.Graphite);
    }

    private double Ratio => RatioFor(_loaded?.Key, IsEncoding ? _runCq : CqOf(_loaded));

    private TrackViewModel? NextQueued => _tracks.FirstOrDefault(t => t.IsQueueable);

    private TrackViewModel? LastFailed => _tracks
        .Where(t => t.Kind == TrackKind.Failed)
        .OrderByDescending(t => t.FailedAt ?? DateTimeOffset.MinValue)
        .FirstOrDefault();

    /// <summary>The run lamp's word for a phase.</summary>
    public static string PhaseWord(EpisodePhase phase) => phase switch
    {
        EpisodePhase.Probing => "Reading",
        EpisodePhase.Copying => "Copying",
        EpisodePhase.Encoding => "Encoding",
        EpisodePhase.RestoringFonts => "Restoring fonts",
        EpisodePhase.Verifying => "Checking",
        EpisodePhase.Uploading => "Uploading",
        _ => "Swapping",
    };

    /// <summary>The frame rate the time left is figured at: the run's smoothed speed, else the learned one.</summary>
    private double SpeedFps => _estimator?.Speed ?? _rates.EncodeFps;

    /// <summary>What an episode's steps are expected to take.</summary>
    private EpisodeEstimate TimingFor(TrackViewModel t)
    {
        var replacing = (_runSettings is { } run && IsEncoding ? run : _settings).ReplaceOriginals;
        return EpisodeEstimate.For(t.Record.FrameCount ?? 0, t.Record.SizeBytes,
            replacing ? (long)(t.Record.SizeBytes * Ratio) : 0, _rates);
    }

    /// <summary>The copying, checking and uploading still to come for every episode to do.</summary>
    private TimeSpan OtherLeft()
    {
        var seconds = _tracks.Where(t => t.IsQueueable).Sum(t => TimingFor(t).OtherSeconds);
        if (_current is not null && _timing is { } timing)
        {
            seconds += timing.OtherSecondsLeft(_phase, _step);
        }

        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Frames still to encode for every episode to do, less what the current one has done.</summary>
    private long FramesLeft()
    {
        var frames = _tracks.Where(t => t.IsQueueable || t.Kind == TrackKind.Encoding).Sum(t => t.Record.FrameCount ?? 0);
        var done = _current?.Record.FrameCount is { } f ? (long)(f * _progress) : 0;
        return Math.Max(0, frames - done);
    }

    /// <summary>
    /// The time left as the counter shows it. During a run the estimator counts it down with the
    /// clock; before one, it is the measured-speed figure. Both round the way the display does.
    /// </summary>
    private TimeSpan TimeLeft => TimeSpan.FromMinutes(ShowLeftMinutes);

    private int ShowLeftMinutes => Math.Min(99 * 60 + 59, ShowLeftMinutesUncapped);

    /// <summary>The show's minutes left before the deck counter's 99:59 cap. The mini cassette shows more.</summary>
    private int ShowLeftMinutesUncapped => _estimator is { } e
        ? e.DisplayMinutes(_s.Now())
        : TimeLeftEstimator.RoundForDisplay(SizeEstimate.EncodeTime(FramesLeft(), _rates.EncodeFps) + OtherLeft());

    private long After(TrackViewModel t) => t.Kind switch
    {
        TrackKind.Shrunk => t.NewBytes ?? t.OriginalBytes,
        TrackKind.Queued or TrackKind.Failed or TrackKind.Encoding => (long)(t.OriginalBytes * Ratio),
        _ => t.OriginalBytes,
    };

    private static int NearestDetent(int cq) =>
        CqDetents.Select((d, i) => (Distance: Math.Abs(d - cq), Index: i)).OrderBy(x => x.Distance).ThenByDescending(x => x.Index).First().Index;
}
