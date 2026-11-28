using ShrinkRay.Theme.Mechanics;

namespace ShrinkRay.Theme.Tests;

public class WindMathTests
{
    private const long Gb = 1_000_000_000;

    [Fact]
    public void The_counter_reads_the_whole_percent_saved_rounded_as_the_row_rounds_it()
    {
        Assert.Equal(54, WindMath.SavedPercent(2_410_000_000, 1_120_000_000));
        Assert.Equal("54", WindMath.SavedDigits(2_410_000_000, 1_120_000_000));
        Assert.Equal(" 9", WindMath.SavedDigits(10 * Gb, 9_100_000_000));
    }

    [Fact]
    public void A_saving_stays_between_nothing_and_ninety_nine_percent()
    {
        Assert.Equal(0, WindMath.SavedPercent(Gb, 2 * Gb));
        Assert.Equal(99, WindMath.SavedPercent(Gb, 0));
        Assert.Equal(0, WindMath.SavedPercent(0, Gb));
    }

    [Fact]
    public void The_ring_starts_at_the_full_pack_and_lands_on_the_new_one()
    {
        Assert.Equal(1, WindMath.RingScale(0.4, 0), 6);
        Assert.Equal(ReelMath.PackRadius(0.4) / ReelMath.FullPackRadius, WindMath.RingScale(0.4, 1), 6);
        Assert.Equal(1, WindMath.RingScale(1, 1), 6);
    }

    [Fact]
    public void The_payoff_runs_in_order_count_then_row_then_totals()
    {
        Assert.True(WindMath.RingDropStart < WindMath.RingDropEnd);

        // The row stamps only once the count has landed, and the totals roll after the row.
        Assert.True(WindMath.CountStart + RollMath.Time <= WindMath.RowStampAt);
        Assert.True(WindMath.RowStampAt < WindMath.TotalsRollAt);
        Assert.True(WindMath.TotalsRollAt < WindMath.FadeStart);
        Assert.True(WindMath.FadeStart < WindMath.End);
        Assert.Equal(WindMath.WhipTurns.Order(), WindMath.WhipTurns);
    }
}
