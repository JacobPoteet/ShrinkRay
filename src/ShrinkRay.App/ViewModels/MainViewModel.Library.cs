using System.Collections.ObjectModel;
using System.Globalization;
using ShrinkRay.App.Mvvm;
using ShrinkRay.Core.Library;
using ShrinkRay.Core.Media;

namespace ShrinkRay.App.ViewModels;

/// <summary>
/// What monitor A lists: the candidate shows or films, from the library the TV and Film switch
/// picks, narrowed by the search and in name order or by what they would save, and the size
/// estimates behind that order.
/// </summary>
public sealed partial class MainViewModel
{
    private SizeModel _sizes = SizeModel.Empty;
    private string _search = "";

    /// <summary>The rows monitor A shows, in its order. <see cref="Shows"/> holds every candidate by name.</summary>
    public ObservableCollection<ShowRowViewModel> VisibleShows { get; } = [];

    /// <summary>Switches the list between name order and the most to save first.</summary>
    public RelayCommand ToggleSortCommand { get; private set; } = null!;

    public RelayCommand ClearSearchCommand { get; private set; } = null!;

    /// <summary>Switches monitor A to the TV library.</summary>
    public RelayCommand ShowTvCommand { get; private set; } = null!;

    /// <summary>Switches monitor A to the film library.</summary>
    public RelayCommand ShowFilmsCommand { get; private set; } = null!;

    /// <summary>The library monitor A lists. Rows from both are scanned; the switch only picks which show.</summary>
    public LibraryKind LibraryMode => _prefs.LibraryMode;

    /// <summary>The switch's Film chip. Checking it lists the film library.</summary>
    public bool IsFilmMode
    {
        get => LibraryMode == LibraryKind.Film;
        set => PickMode(value, LibraryKind.Film);
    }

    /// <summary>The switch's TV chip.</summary>
    public bool IsTvMode
    {
        get => !IsFilmMode;
        set => PickMode(value, LibraryKind.Tv);
    }

    // A radio chip only ever reports being checked; unchecking follows from the other one.
    private void PickMode(bool chosen, LibraryKind mode)
    {
        if (chosen)
        {
            SetLibraryMode(mode);
        }
        else
        {
            Raise(nameof(IsFilmMode), nameof(IsTvMode));
        }
    }

    /// <summary>The library heading's word, which follows the switch.</summary>
    public string LibraryHeading => IsFilmMode ? "Films" : "Library";

    /// <summary>The list's name for screen readers.</summary>
    public string LibraryListName => IsFilmMode ? "Films to shrink" : "Shows to shrink";

    /// <summary>The library folder of the mode on show.</summary>
    private string ModeRoot => _settings.RootFor(LibraryMode);

    /// <summary>How many rows the mode on show has, before the search.</summary>
    private int ModeRows => Shows.Count(r => r.Kind == LibraryMode);

    // ---- The film on show ----

    /// <summary>The track list shows a film: its versions, with no season chips.</summary>
    public bool IsFilmShown => ShownShow?.IsFilm ?? false;

    /// <summary>
    /// The film's spec line over its versions, such as <c>1080P · SDR · H.264 · 2H 12M</c>, from the
    /// version that has work to do, else the first. Empty for a show.
    /// </summary>
    public string FilmSpec => ShownShow is { IsFilm: true } film ? FilmSpecFor(film).ToUpperInvariant() : "";

    /// <summary>The first column's head on the J-card: Ep for a show, Ver for a film's versions.</summary>
    public string TrackCodeHeading => IsFilmShown ? "Ver" : "Ep";

    /// <summary>The time-left counter's label, which names what is on the tape.</summary>
    public string ShowLeftLabel => _loaded?.IsFilm == true ? "Film left" : "Show left";

    /// <summary>The footer's saved counter label.</summary>
    public string SavedHereLabel => _loaded?.IsFilm == true ? "Saved · this film" : "Saved · this show";

    /// <summary>The footer's size bar label.</summary>
    public string SizeWhenDoneLabel => _loaded?.IsFilm == true ? "Film size when done" : "Show size when done";

    /// <summary>What one item on the tape is, in the deck's words: an episode, or a film.</summary>
    public string ItemWord => _loaded?.IsFilm == true ? "film" : "episode";

    /// <summary>The plate on the progress counter.</summary>
    public string ProgressPlate => _loaded?.IsFilm == true ? "Film" : "Episode";

    public string SkipName => $"Skip this {ItemWord}";

    public string CloseAfterLabel => $"Close after this {ItemWord}";

    public string CloseAfterName => $"Let this {ItemWord} finish, then close ShrinkRay";

    /// <summary>The item running, as the cards name it: S01E04 for an episode, the film's name for a film.</summary>
    private string? CurrentName => _current is null ? null : _loaded?.IsFilm == true ? _current.Title : _current.Code;

    public string SavedHereName => _loaded?.IsFilm == true ? "Gigabytes saved in this film" : "Gigabytes saved in this show";

    /// <summary>The search box's name, for the library on show.</summary>
    public string FindName => IsFilmMode ? "Find a film by name" : "Find a show by name";

    /// <summary>The empty deck's prompt, for the library on show.</summary>
    public string EmptyDeckText => IsFilmMode ? "Pick a film from the library" : "Pick a show from the library";

    private void RaiseItemWords() => Raise(nameof(ItemWord), nameof(ProgressPlate), nameof(SkipName), nameof(CloseAfterLabel),
        nameof(CloseAfterName), nameof(ShowLeftLabel), nameof(SavedHereLabel), nameof(SizeWhenDoneLabel), nameof(SavedHereName),
        nameof(ShowLeftName), nameof(ShowLeftDetail), nameof(RunLeftDetail), nameof(TourEncodeText));

    /// <summary>The track list's name for screen readers.</summary>
    public string TracksName => IsFilmShown ? "Versions of this film" : "Episodes in this season";

    private string FilmSpecFor(ShowScan film)
    {
        var record = film.Episodes.FirstOrDefault(e => e.IsEligible) ?? film.Episodes.FirstOrDefault();
        if (record is null)
        {
            return "";
        }

        var parts = new List<string>();
        if (FilmName.Resolution(record.Width, record.Height) is { Length: > 0 } size)
        {
            parts.Add(size);
        }

        if (record.IsHdr is { } hdr)
        {
            parts.Add(hdr ? "HDR" : "SDR");
        }

        if (record.VideoCodec.Length > 0)
        {
            parts.Add(ShowSummary.CodecName(record.VideoCodec));
        }

        if (record.DurationSeconds is > 0 and var seconds)
        {
            var time = TimeSpan.FromSeconds(seconds);
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}h {time.Minutes:00}m"));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>The CQ a show or film encodes at: its own, else its library's default.</summary>
    private int CqOf(ShowScan? scan) => scan is null ? _settings.DefaultCqFor(LibraryMode) : _settings.CqFor(scan.Kind, scan.Name);

    /// <summary>Lists one library on monitor A. The tape, the run and the queue carry on as they are.</summary>
    private void SetLibraryMode(LibraryKind mode)
    {
        if (mode == LibraryKind.Film && !_settings.HasFilmLibrary)
        {
            mode = LibraryKind.Tv;
        }

        if (_prefs.LibraryMode != mode)
        {
            _prefs = _prefs with { LibraryMode = mode };
            SavePreferences();
        }

        Raise(nameof(LibraryMode), nameof(IsFilmMode), nameof(IsTvMode), nameof(LibraryHeading), nameof(LibraryListName),
            nameof(LibraryTooltip), nameof(FindName), nameof(EmptyDeckText));
        Arrange();
        SyncQualityChips();
        RefreshRunLamp();
    }

    /// <summary>Part of a show's name; the list holds only the shows that carry it.</summary>
    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value ?? ""))
            {
                ClearSearchCommand.Refresh();
                Arrange();
            }
        }
    }

    public bool SortBySavings => _prefs.SortBySavings;

    /// <summary>The sort key's text: the order the list is in.</summary>
    public string SortText => SortBySavings ? "Most to save" : "A to Z";

    /// <summary>The sort key's tooltip, which also names the number beside each row.</summary>
    public string SortName => SortBySavings
        ? "Listed by what they would save, in GB. List by name instead"
        : "Listed by name, with each size in GB. List by what they would save instead";

    private void CreateLibraryCommands()
    {
        ToggleSortCommand = new RelayCommand(() =>
        {
            _prefs = _prefs with { SortBySavings = !_prefs.SortBySavings };
            SavePreferences();
            Raise(nameof(SortBySavings), nameof(SortText), nameof(SortName));
            RefreshShowDetails();
        });
        ClearSearchCommand = new RelayCommand(() => Search = "", () => _search.Length > 0);
        ShowTvCommand = new RelayCommand(() => SetLibraryMode(LibraryKind.Tv));
        ShowFilmsCommand = new RelayCommand(() => SetLibraryMode(LibraryKind.Film), () => _settings.HasFilmLibrary);    }

    /// <summary>Learns the size estimates again, after the ledger or the library changed.</summary>
    private void LearnSizes() => _sizes = SizeModel.From(_s.Ledger.All(), _settings.LibraryRoot, _settings.FilmLibraryRoot);

    /// <param name="key">The show's or film's <see cref="ShowScan.Key"/>.</param>
    private double RatioFor(string? key, int cq) => _sizes.RatioFor(key, cq);

    private long SavingsFor(ShowRowViewModel row) =>
        row.Summary.ProjectedSavingsAt(RatioFor(row.Key, CqOf(row.Scan)));

    /// <summary>
    /// Brings the visible list in line with the search and the order. Rows are moved rather than
    /// rebuilt, so the cursor stays on its show.
    /// </summary>
    private void Arrange()
    {
        var wanted = Shows.Where(r => r.Kind == LibraryMode && r.FolderName.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase));
        var target = (SortBySavings ? wanted.OrderByDescending(SavingsFor) : wanted).ToList();
        foreach (var gone in VisibleShows.Except(target).ToList())
        {
            VisibleShows.Remove(gone);
        }

        for (var i = 0; i < target.Count; i++)
        {
            var at = VisibleShows.IndexOf(target[i]);
            if (at < 0)
            {
                VisibleShows.Insert(i, target[i]);
            }
            else if (at != i)
            {
                VisibleShows.Move(at, i);
            }
        }

        // A search that hid the cursor's show took the cursor with it. It comes back with the show.
        if (_selectedShow is null
            && VisibleShows.FirstOrDefault(r => string.Equals(r.Key, ShownShow?.Key, StringComparison.OrdinalIgnoreCase)) is { } shown)
        {
            Set(ref _selectedShow, shown, nameof(SelectedShow));
        }

        Raise(nameof(MonitorMessage));
    }
}
