using ShrinkRay.App.Services;
using ShrinkRay.App.ViewModels;
using ShrinkRay.Core.Media;
using ShrinkRay.Core.Settings;

namespace ShrinkRay.App.Tests;

/// <summary>The film library: a second library beside TV, one film to a row.</summary>
public class FilmLibraryTests
{
    private const string Films = @"X:\Films";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static string FilmPath(string film, string version = "") =>
        $@"{Films}\{film}\{film}{version}.mkv";

    private static string AddFilm(DeckRig rig, string film, string codec = "h264", int width = 1920, int height = 1080,
        string version = "", string? transfer = "bt709")
    {
        var path = FilmPath(film, version);
        rig.Disk.AddFile(path, 20 * DeckRig.Gigabyte);
        rig.Probe.Results[path] = new MediaInfo
        {
            FileName = path,
            FormatName = "matroska,webm",
            DurationSeconds = 7920,
            Streams =
            [
                new MediaStream
                {
                    Index = 0, Type = StreamType.Video, CodecName = codec, FrameRate = 23.976,
                    Width = width, Height = height, ColorTransfer = transfer,
                },
                new MediaStream { Index = 1, Type = StreamType.Audio, CodecName = "dts" },
            ],
        };
        return path;
    }

    /// <summary>Two shows, and a film library with two H.264 rips, a 4K HEVC film and one with both.</summary>
    private static DeckRig Library()
    {
        var rig = new DeckRig();
        rig.Add("Bluey", 1, 1);
        rig.Add("Scrubs", 1, 1);
        rig.Settings.FilmLibraryRoot = Films;
        AddFilm(rig, "Heat (1995)");
        AddFilm(rig, "Collateral (2004)");
        AddFilm(rig, "Dune (2021)", "hevc", 3840, 2160, transfer: "smpte2084");
        AddFilm(rig, "Alien (1979)", "hevc", 3840, 1600, " - 2160p");
        AddFilm(rig, "Alien (1979)", version: " - 1080p");
        return rig;
    }

    private static ShowRowViewModel Row(MainViewModel vm, string name) => vm.Shows.Single(s => s.FolderName == name);

    private static async Task<MainViewModel> StartedAsync(DeckRig rig, DeckPreferences? prefs = null)
    {
        var vm = rig.Create(prefs);
        await vm.StartAsync();
        return vm;
    }

    [Fact]
    public async Task The_switch_lists_one_library_at_a_time()
    {
        var vm = await StartedAsync(Library());

        Assert.True(vm.HasFilmLibrary);
        Assert.True(vm.IsTvMode);
        Assert.Equal(["Bluey", "Scrubs"], vm.VisibleShows.Select(r => r.FolderName));

        vm.IsFilmMode = true;

        Assert.Equal(LibraryKind.Film, vm.LibraryMode);
        Assert.Equal("Films", vm.LibraryHeading);
        Assert.Equal("Films to shrink", vm.LibraryListName);
        Assert.Equal(["Alien (1979)", "Collateral (2004)", "Heat (1995)"], vm.VisibleShows.Select(r => r.FolderName));
        Assert.Contains("1 already HEVC", vm.LibraryTooltip);
        Assert.StartsWith(Films, vm.LibraryTooltip);
    }

    [Fact]
    public async Task The_library_on_show_is_remembered()
    {
        var rig = Library();
        var vm = await StartedAsync(rig);

        vm.ShowFilmsCommand.Execute(null);

        Assert.Equal(LibraryKind.Film, rig.SavedPreferences!.LibraryMode);
        var again = await StartedAsync(rig, rig.SavedPreferences);
        Assert.True(again.IsFilmMode);
    }

    [Fact]
    public async Task Without_a_film_library_the_deck_is_tv_alone()
    {
        var rig = Library();
        rig.Settings.FilmLibraryRoot = "";
        var vm = await StartedAsync(rig, new DeckPreferences { LibraryMode = LibraryKind.Film });

        Assert.False(vm.HasFilmLibrary);
        Assert.False(vm.ShowFilmsCommand.CanExecute(null));
        Assert.All(vm.Shows, r => Assert.Equal(LibraryKind.Tv, r.Kind));
        Assert.Equal("Not set", vm.FilmLibraryText);
    }

    [Fact]
    public async Task The_quality_row_follows_the_switch_not_the_tape()
    {
        var rig = Library();
        rig.Settings.FilmCqOverrides["Heat (1995)"] = 22;
        var vm = await StartedAsync(rig, new DeckPreferences { LastShow = "film:Heat (1995)" });
        var detents = MainViewModel.CqDetents.ToList();
        Assert.Equal(detents.IndexOf(26), vm.RecommendedCqIndex);
        Assert.Equal(22, vm.Cq);

        vm.IsTvMode = true;

        Assert.Equal("Heat (1995)", vm.LoadedName);
        Assert.Equal(detents.IndexOf(28), vm.RecommendedCqIndex);
        Assert.Equal(28, vm.Cq);
        Assert.False(vm.CanEditQuality);
        Assert.Equal("Pick a show to set its quality", vm.CqCaption);

        vm.IsFilmMode = true;

        Assert.Equal(22, vm.Cq);
        Assert.True(vm.CanEditQuality);
        Assert.StartsWith("Heat (1995)", vm.CqCaption);
    }

    [Fact]
    public async Task A_film_lists_its_versions_under_a_spec_line_with_no_seasons()
    {
        var vm = await StartedAsync(Library());
        vm.IsFilmMode = true;

        vm.SelectedShow = Row(vm, "Alien (1979)");

        Assert.Equal("Alien (1979)", vm.LoadedName);
        Assert.True(vm.IsFilmShown);
        Assert.Empty(vm.Seasons);
        Assert.Equal("Ver", vm.TrackCodeHeading);
        Assert.Equal("Versions of this film", vm.TracksName);
        Assert.Equal("1080P · SDR · H.264 · 2H 12M", vm.FilmSpec);
        Assert.Equal(["2160p", "1080p"], vm.Tracks.Select(t => t.Code));
        Assert.Equal(TrackKind.Skipped, vm.Tracks[0].Kind);
        Assert.Equal(TrackKind.Queued, vm.Tracks[1].Kind);
        Assert.Contains("2 files, 1080p · SDR · H.264", Row(vm, "Alien (1979)").Detail);
        Assert.Equal("1080p", vm.LabelEpisode);
        Assert.Equal("", vm.LabelEpisodeTitle);
        Assert.Equal("Film left", vm.ShowLeftLabel);
        Assert.Equal("Saved · this film", vm.SavedHereLabel);
        Assert.Equal("------", vm.EpisodeDigits);
    }

    [Fact]
    public async Task A_show_keeps_its_season_chips()
    {
        var vm = await StartedAsync(Library(), new DeckPreferences { LastShow = "Scrubs" });

        Assert.Equal("Scrubs", vm.LoadedName);
        Assert.False(vm.IsFilmShown);
        Assert.Single(vm.Seasons);
        Assert.Equal("Ep", vm.TrackCodeHeading);
        Assert.Equal("", vm.FilmSpec);
        Assert.Equal("Show left", vm.ShowLeftLabel);
        Assert.Equal("Show size when done", vm.SizeWhenDoneLabel);
    }

    [Fact]
    public async Task A_film_encodes_at_the_film_quality()
    {
        var rig = Library();
        var vm = await StartedAsync(rig, new DeckPreferences { LastShow = "film:Heat (1995)" });
        Assert.True(vm.IsFilmMode);
        Assert.Equal("Heat (1995)", vm.LoadedName);
        Assert.Equal(ShrinkRaySettings.DefaultFilmCq, vm.Cq);
        Assert.Equal(vm.RecommendedCqIndex, vm.CqIndex);

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        Assert.Equal([FilmPath("Heat (1995)")], rig.Runner.Ran);
        Assert.Equal(26, Assert.Single(rig.RunSettings).CqForPath(FilmPath("Heat (1995)")));
        Assert.Equal("film:Heat (1995)", rig.SavedPreferences!.LastShow);
    }

    [Fact]
    public async Task Stopping_a_film_talks_about_the_film()
    {
        var rig = Library();
        var heat = FilmPath("Heat (1995)");
        rig.Runner.Hold[heat] = new TaskCompletionSource();
        var vm = await StartedAsync(rig, new DeckPreferences { LastShow = "film:Heat (1995)" });
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        vm.StopCommand.Execute(null);

        Assert.Equal("After this film", vm.StopPrimaryLabel);
        Assert.Equal("Stop after this film finishes", vm.StopPrimaryName);
        Assert.StartsWith("Heat (1995) is part way through", vm.StopCardText);
        Assert.Equal("Film", vm.ProgressPlate);
        Assert.Equal("Skip this film", vm.SkipName);
        Assert.Equal("Close after this film", vm.CloseAfterLabel);
        Assert.StartsWith("Film time left", vm.ShowLeftName);
        Assert.EndsWith("for this film", vm.RunLeftDetail);
        Assert.Equal("Gigabytes saved in this film", vm.SavedHereName);
        Assert.StartsWith("1080p, ", vm.EpisodeDetail);

        vm.StopPrimaryCommand.Execute(null);

        Assert.Equal("Last film", vm.StopCardHeading);
        Assert.Equal("Last film", vm.RunLamp.Label);
        Assert.Equal("Stopping after this film", vm.StopKeyName);

        rig.Runner.Hold[heat].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
    }

    [Fact]
    public async Task The_film_library_names_films_when_nothing_is_loaded()
    {
        var vm = await StartedAsync(Library(), new DeckPreferences { LibraryMode = LibraryKind.Film });

        Assert.Equal("Find a film by name", vm.FindName);
        Assert.Equal("Pick a film from the library", vm.EmptyDeckText);
        Assert.Equal("Pick a film to set its quality", vm.CqCaption);

        vm.IsTvMode = true;

        Assert.Equal("Find a show by name", vm.FindName);
        Assert.Equal("Pick a show from the library", vm.EmptyDeckText);
    }

    [Fact]
    public async Task A_full_scratch_disk_names_the_film_file()
    {
        var rig = Library();
        rig.FreeBytes = 1;
        var vm = await StartedAsync(rig, new DeckPreferences { LastShow = "film:Heat (1995)" });

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        Assert.Empty(rig.Runner.Ran);
        Assert.Contains("GB free and Heat (1995) needs about", vm.Notice);
    }

    [Fact]
    public async Task The_quality_row_sets_a_film_override_and_the_film_default_clears_it()
    {
        var rig = Library();
        var vm = await StartedAsync(rig, new DeckPreferences { LastShow = "film:Heat (1995)" });

        vm.CqIndex = MainViewModel.CqDetents.ToList().IndexOf(22);

        Assert.Equal(22, rig.Settings.FilmCqOverrides["Heat (1995)"]);
        Assert.Empty(rig.Settings.ShowCqOverrides);
        Assert.True(vm.HasCqOverride);
        Assert.EndsWith("per file", vm.EstimateText);

        vm.CqIndex = MainViewModel.CqDetents.ToList().IndexOf(26);

        Assert.Empty(rig.Settings.FilmCqOverrides);
        Assert.False(vm.HasCqOverride);
    }

    [Fact]
    public async Task Queued_films_run_after_the_tape()
    {
        var rig = Library();
        var vm = await StartedAsync(rig, new DeckPreferences { LastShow = "Scrubs" });
        vm.IsFilmMode = true;

        foreach (var row in vm.VisibleShows.ToList())
        {
            row.QueueCommand!.Execute(null);
        }

        Assert.Equal(["film:Alien (1979)", "film:Collateral (2004)", "film:Heat (1995)"], vm.QueuedShows);
        Assert.StartsWith("QUEUE 3 FILMS", vm.QueueLine);
        Assert.Equal("1. Alien (1979)\n2. Collateral (2004)\n3. Heat (1995)", vm.QueueDetail);
        Assert.Equal("Scrubs", vm.LoadedName);

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        Assert.Equal(
            [DeckRig.Episode("Scrubs", 1, 1), FilmPath("Alien (1979)", " - 1080p"), FilmPath("Collateral (2004)"), FilmPath("Heat (1995)")],
            rig.Runner.Ran);
        Assert.Empty(vm.QueuedShows);
        Assert.Equal("Heat (1995)", vm.LoadedName);
    }

    [Fact]
    public async Task A_film_and_a_show_with_one_name_stay_apart()
    {
        var rig = Library();
        rig.Add("Heat (1995)", 1, 1);
        var vm = await StartedAsync(rig);

        vm.VisibleShows.Single(r => r.FolderName == "Heat (1995)").QueueCommand!.Execute(null);
        vm.IsFilmMode = true;
        vm.VisibleShows.Single(r => r.FolderName == "Heat (1995)").QueueCommand!.Execute(null);

        Assert.Equal(["Heat (1995)", "film:Heat (1995)"], vm.QueuedShows);
        Assert.Equal(2, vm.Shows.Count(r => r.FolderName == "Heat (1995)"));
    }

    [Fact]
    public async Task A_film_queued_while_its_library_is_offline_stays_queued()
    {
        var rig = Library();
        var prefs = new DeckPreferences { Queue = ["film:Heat (1995)", "Gone Show"] };
        rig.Settings.FilmLibraryRoot = @"Y:\Offline Films";

        var vm = await StartedAsync(rig, prefs);

        Assert.Equal(["film:Heat (1995)"], vm.QueuedShows);
        Assert.Contains("Film library not found", vm.AttentionDetail + vm.RunLamp.Label);
    }

    [Fact]
    public async Task Choosing_a_film_library_lists_it_and_clearing_it_goes_back_to_tv()
    {
        var rig = Library();
        rig.Settings.FilmLibraryRoot = "";
        var vm = await StartedAsync(rig);
        rig.PickedFolder = Films + @"\";

        vm.ChooseFilmLibraryCommand.Execute(null);
        await WaitForAsync(() => vm.VisibleShows.Count == 3);

        Assert.Equal(Films, rig.Settings.FilmLibraryRoot);
        Assert.True(vm.IsFilmMode);
        Assert.True(vm.ClearFilmLibraryCommand.CanExecute(null));

        vm.ClearFilmLibraryCommand.Execute(null);
        await WaitForAsync(() => vm.Shows.All(r => r.Kind == LibraryKind.Tv) && vm.Shows.Count == 2);

        Assert.Equal("", rig.Settings.FilmLibraryRoot);
        Assert.True(vm.IsTvMode);
        Assert.False(vm.HasFilmLibrary);
    }

    [Fact]
    public async Task Dropping_a_film_folder_selects_the_film_and_never_moves_the_tv_library()
    {
        var rig = Library();
        var vm = await StartedAsync(rig);

        Assert.True(vm.DropFolder($@"{Films}\Collateral (2004)"));

        Assert.Equal(DeckRig.Root, rig.Settings.LibraryRoot);
        Assert.True(vm.IsFilmMode);
        Assert.Equal("Collateral (2004)", vm.LoadedName);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "Timed out waiting for the deck.");
            await Task.Delay(10);
        }
    }
}
