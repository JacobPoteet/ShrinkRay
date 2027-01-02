using ShrinkRay.App.Services;
using ShrinkRay.App.ViewModels;

namespace ShrinkRay.App.Tests;

public class DemoTests
{
    private static async Task<MainViewModel> StartedDemoAsync()
    {
        var services = DemoComposition.Create(action => action(), timeScale: 0.001, applyTheme: (_, _) => { });
        var vm = new MainViewModel(services, DemoComposition.Settings(),
            new DeckPreferences { LastShow = DemoComposition.FirstShow }, DemoComposition.Scratch);
        await vm.StartAsync();
        return vm;
    }

    [Fact]
    public async Task The_demo_opens_on_its_own_library_with_no_setup()
    {
        var vm = await StartedDemoAsync();

        Assert.Equal(DemoComposition.FirstShow, vm.LoadedName);
        // A show an earlier night finished has nothing left, so the library leaves it out.
        Assert.Equal(DemoComposition.Shows.Count(s => s.HasWorkLeft), vm.VisibleShows.Count);
        Assert.True(vm.VisibleShows.Count >= 4);
        Assert.False(vm.IsSetupCardOpen);
    }

    [Fact]
    public async Task The_demo_has_a_film_shelf_where_the_4k_hevc_films_are_already_done()
    {
        var vm = await StartedDemoAsync();

        vm.IsFilmMode = true;

        Assert.Equal(DemoComposition.Films.Count(f => f.HasWorkLeft), vm.VisibleShows.Count);
        Assert.Contains(DemoComposition.Films, f => !f.HasWorkLeft);
        vm.SelectedShow = vm.VisibleShows.Single(r => r.FolderName == "Agent 327 (2017)");
        Assert.Equal(["2160p", "1080p"], vm.Tracks.Select(t => t.Code));
        Assert.StartsWith("1080P · SDR · H.264", vm.FilmSpec);
    }

    [Fact]
    public async Task A_demo_encode_replaces_an_episode_and_asks_for_the_shrink_wind()
    {
        var vm = await StartedDemoAsync();

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.NotNull(vm.Wind);
        Assert.True(vm.Wind!.OutputBytes < vm.Wind.SourceBytes);

        // The deck has moved on by the time the wind plays, so it carries the finished episode for the label.
        Assert.Equal(vm.Tracks[^1].Code, vm.Wind.Episode);
        Assert.Equal(vm.Tracks[^1].Title, vm.Wind.EpisodeTitle);
        Assert.True(vm.Tracks[0].IsStamped);
    }

    [Fact]
    public async Task A_paced_demo_slows_the_decks_clock_to_match()
    {
        var services = DemoComposition.Create(action => action(), timeScale: 1000, applyTheme: (_, _) => { });
        var before = services.Now();

        await Task.Delay(200);

        Assert.InRange(services.Now() - before, TimeSpan.Zero, TimeSpan.FromMilliseconds(50));
    }

    [Fact]
    public async Task Every_demo_episode_is_a_blu_ray_style_mkv_and_one_show_is_already_hevc()
    {
        var services = DemoComposition.Create(action => action(), applyTheme: (_, _) => { });
        var shows = services.Disk.EnumerateDirectories(DemoComposition.Root).ToList();
        Assert.Equal(DemoComposition.Shows.Length, shows.Count);

        var codecs = new HashSet<string>();
        foreach (var season in shows.SelectMany(services.Disk.EnumerateDirectories))
        {
            foreach (var file in services.Disk.EnumerateFiles(season))
            {
                Assert.EndsWith(".mkv", file);
                var info = await services.Probe.ProbeAsync(file, default);
                Assert.Equal(1080, info.VideoStreams.Single().Height);
                codecs.Add(info.VideoStreams.Single().CodecName!);
            }
        }

        Assert.Equal(["h264", "hevc"], codecs.Order());
    }
}
