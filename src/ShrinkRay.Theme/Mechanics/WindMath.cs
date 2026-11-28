using System.Globalization;

namespace ShrinkRay.Theme.Mechanics;

/// <summary>
/// Asks the cassette to play its shrink wind for a file that just went from
/// <paramref name="SourceBytes"/> to <paramref name="OutputBytes"/>. <paramref name="Serial"/>
/// tells one request from the last when two files come out the same size. The label shows
/// <paramref name="Episode"/> and <paramref name="EpisodeTitle"/> while it plays, since the deck
/// has already moved on to the next episode.
/// </summary>
public sealed record TapeWind(long SourceBytes, long OutputBytes, int Serial, string Episode = "", string EpisodeTitle = "");

/// <summary>
/// The arithmetic and the timeline of the shrink wind: the reels whip to the end of the tape, a
/// ring the size of the original pack drops onto the new one and the saving counts up between the
/// reels. The rest of the payoff follows it in order rather than all at once: the track row's
/// stamp lands as the count does, then the show's total rolls.
/// </summary>
public static class WindMath
{
    /// <summary>The reels whip for this long, slowing in steps like a capstan settling.</summary>
    public static readonly TimeSpan Whip = TimeSpan.FromSeconds(0.9);

    /// <summary>The seconds per turn of each step of the whip, fastest first.</summary>
    public static readonly double[] WhipTurns = [0.22, 0.4, 0.8];

    /// <summary>The ring drops from the original's size to the new pack between these times.</summary>
    public static readonly TimeSpan RingDropStart = TimeSpan.FromSeconds(0.15);

    public static readonly TimeSpan RingDropEnd = TimeSpan.FromSeconds(0.75);

    /// <summary>When the saving starts counting up.</summary>
    public static readonly TimeSpan CountStart = TimeSpan.FromSeconds(0.55);

    /// <summary>When the count has landed and the track row's stamp comes down.</summary>
    public static readonly TimeSpan RowStampAt = CountStart + RollMath.Time + TimeSpan.FromSeconds(0.1);

    /// <summary>When the footer's saved totals start to roll, after the row.</summary>
    public static readonly TimeSpan TotalsRollAt = RowStampAt + TimeSpan.FromSeconds(0.35);

    /// <summary>When the readout starts to fade, and when the deck is back to its live reels.</summary>
    public static readonly TimeSpan FadeStart = TimeSpan.FromSeconds(3.4);

    public static readonly TimeSpan End = TimeSpan.FromSeconds(3.8);

    /// <summary>The new file over the old, 0 to 1. Nothing to compare reads as no change.</summary>
    public static double Ratio(long sourceBytes, long outputBytes) =>
        sourceBytes <= 0 || outputBytes < 0 ? 1 : ReelMath.Clamp01((double)outputBytes / sourceBytes);

    /// <summary>
    /// The whole percent saved, 0 to 99, rounded as the track row's stamp rounds it, so the cassette
    /// and the row never disagree.
    /// </summary>
    public static int SavedPercent(long sourceBytes, long outputBytes) =>
        (int)System.Math.Clamp(System.Math.Round((1 - Ratio(sourceBytes, outputBytes)) * 100), 0, 99);

    /// <summary>The counter's digits for the saving: two places, space padded.</summary>
    public static string SavedDigits(long sourceBytes, long outputBytes) =>
        SavedPercent(sourceBytes, outputBytes).ToString(CultureInfo.InvariantCulture).PadLeft(2);

    /// <summary>
    /// How far the ring has shrunk, as a scale of the original pack's radius, at
    /// <paramref name="progress"/> through its drop (0 to 1).
    /// </summary>
    public static double RingScale(double ratio, double progress) =>
        1 - ((1 - (ReelMath.PackRadius(ratio) / ReelMath.FullPackRadius)) * ReelMath.Clamp01(progress));
}
