using ShrinkRay.Theme.Mechanics;

namespace ShrinkRay.App.Tests;

/// <summary>One number per question: what the deck leaves dark, labels, or holds back so the payoff plays in order.</summary>
public class QuietDeckTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task With_no_episode_running_the_episode_readout_is_dark_rather_than_zero()
    {
        var rig = new DeckRig();
        rig.Add("Quiet", 1, 1);
        var vm = await rig.StartedWith("Quiet");

        Assert.Equal("   ", vm.PercentDigits);
        Assert.Equal("No episode running", vm.EpisodeCounterName);
    }

    [Fact]
    public async Task The_library_column_says_what_its_number_is_and_follows_the_sort()
    {
        var rig = new DeckRig();
        rig.Add("Quiet", 1, 1);
        var vm = await rig.StartedWith("Quiet");
        Assert.Equal("Size GB", vm.ColumnHeading);

        vm.ToggleSortCommand.Execute(null);

        Assert.Equal("Saves GB", vm.ColumnHeading);
    }

    [Fact]
    public async Task The_totals_roll_only_after_the_cassette_count_and_the_row_stamp()
    {
        var rig = new DeckRig();
        var one = rig.Add("Quiet", 1, 1);
        var two = rig.Add("Quiet", 1, 2);
        rig.Runner.Hold[two] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Quiet");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        Assert.Equal(one, vm.Tracks[0].Path);
        Assert.True(vm.Tracks[0].IsStamping);
        Assert.Equal(WindMath.TotalsRollAt, vm.SavedRoll!.Delay);
        Assert.Equal(WindMath.TotalsRollAt, vm.LifetimeSavedRoll!.Delay);
        Assert.True(WindMath.RowStampAt < WindMath.TotalsRollAt);

        rig.Runner.Hold[two].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
    }

    [Fact]
    public void The_instrument_bars_read_their_figures_as_fractions_and_keep_the_figures_on_hover()
    {
        var vm = new DeckRig().Create();

        Assert.Equal(0, vm.BitrateFraction);
        Assert.Equal(0, vm.LoadFraction);
        Assert.Equal("Output video 0.0 megabits per second. NVENC load 0 percent", vm.InstrumentsDetail);
    }
}
