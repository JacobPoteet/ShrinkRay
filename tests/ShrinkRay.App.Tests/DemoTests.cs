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
        Assert.Equal(DemoComposition.Shows.Count(s => s.HasWorkLeft), vm.Shows.Count);
        Assert.True(vm.Shows.Count >= 4);
        Assert.False(vm.IsSetupCardOpen);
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
