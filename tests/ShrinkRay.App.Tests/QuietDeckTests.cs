using ShrinkRay.App.ViewModels;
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
        Assert.Equal("Bitrate and NVENC load read while an episode encodes", vm.InstrumentsDetail);
    }

    [Fact]
    public async Task While_the_wind_plays_the_deck_holds_on_the_finished_episode_then_switches_over_at_once()
    {
        var rig = new DeckRig();
        rig.Add("Quiet", 1, 1);
        var two = rig.Add("Quiet", 1, 2);
        rig.Runner.Hold[two] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Quiet");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        // The engine is on the second episode, but the deck still reads the first one, done.
        Assert.True(vm.IsHoldingPayoff);
        Assert.Equal("100", vm.PercentDigits);
        Assert.Equal(1, vm.EpisodeFraction);
        Assert.Equal("Swapped", vm.RunLamp.Label);
        Assert.Equal(TrackKind.Queued, vm.Tracks[1].Kind);

        rig.AfterTheWind(vm);

        Assert.False(vm.IsHoldingPayoff);
        Assert.Equal(TrackKind.Encoding, vm.Tracks[1].Kind);
        Assert.Equal("NOW", vm.Tracks[1].StatusText);
        Assert.Equal(ScriptedRunner.Percent(ScriptedRunner.Timing.Fraction(Core.Pipeline.EpisodePhase.Encoding, 0.5)), vm.PercentDigits);
        Assert.NotEqual("Swapped", vm.RunLamp.Label);

        rig.Runner.Hold[two].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
    }

    [Fact]
    public async Task A_replaced_row_names_the_size_it_was_and_the_show_left_readout_gives_a_finish_time()
    {
        var rig = new DeckRig();
        rig.Add("Quiet", 1, 1);
        var two = rig.Add("Quiet", 1, 2);
        rig.Runner.Hold[two] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Quiet");
        Assert.Equal("", vm.FinishText);
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        Assert.Contains("Was 1.00 GB", vm.Tracks[0].Detail);
        Assert.StartsWith("Done ~", vm.FinishText);

        rig.Runner.Hold[two].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
    }
}
