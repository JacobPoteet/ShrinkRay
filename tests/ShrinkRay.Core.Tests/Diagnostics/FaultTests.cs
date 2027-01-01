using ShrinkRay.Core.Diagnostics;
using ShrinkRay.Core.Media;
using ShrinkRay.Core.Pipeline;
using ShrinkRay.Core.Processes;
using ShrinkRay.Core.Settings;
using ShrinkRay.Core.Swap;
using ShrinkRay.Core.Verification;

namespace ShrinkRay.Core.Tests.Diagnostics;

public class FaultTests
{
    private const string Episode = @"\\server\TV\Some Show\Season 01\Some Show - S01E01.mkv";

    private static PipelineResult Failed(Exception error) => new(PipelineOutcome.Failed, error.Message) { Error = error };

    private static PipelineResult FailedChecks(double outputSeconds, bool decodes, int outputAudio = 1)
    {
        static MediaInfo Info(string codec, double seconds, int audio) => new()
        {
            FileName = Episode,
            FormatName = "matroska,webm",
            DurationSeconds = seconds,
            Streams =
            [
                new MediaStream { Index = 0, Type = StreamType.Video, CodecName = codec },
                .. Enumerable.Range(1, audio).Select(i => new MediaStream { Index = i, Type = StreamType.Audio, CodecName = "aac" }),
            ],
        };
        var checks = OutputVerifier.Verify(new VerificationInput(Info("h264", 1320, 1), Info("hevc", outputSeconds, outputAudio), 1000, 500, decodes), new ShrinkRaySettings());
        return new PipelineResult(PipelineOutcome.Failed, string.Join("; ", checks.Reasons), checks);
    }

    [Fact]
    public void A_failed_check_is_named_without_its_numbers_and_waits_for_a_second_file()
    {
        var fault = Fault.From(Episode, FailedChecks(1326, decodes: false))!;

        Assert.Equal((FaultKind.Check, "duration, full decode", "HandBrakeCLI", 2), (fault.Kind, fault.What, fault.Tool, fault.Needed));
        Assert.Contains("1326 s", fault.Message);
        Assert.Contains(Episode, fault.Message);
    }

    [Fact]
    public void Losing_a_track_is_filed_on_the_first_file()
    {
        var fault = Fault.From(Episode, FailedChecks(1320, decodes: true, outputAudio: 0))!;

        Assert.Equal(("audio streams", 1), (fault.What, fault.Needed));
    }

    [Theory]
    [InlineData(PipelineOutcome.Replaced)]
    [InlineData(PipelineOutcome.KeptOriginal)]
    [InlineData(PipelineOutcome.Skipped)]
    [InlineData(PipelineOutcome.SourceChanged)]
    public void An_episode_that_ended_as_planned_is_no_fault(PipelineOutcome outcome) =>
        Assert.Null(Fault.From(Episode, new PipelineResult(outcome, "x")));

    [Fact]
    public void A_share_that_dropped_is_no_fault_but_a_crash_on_one_is()
    {
        Assert.Null(Fault.From(Episode, Failed(new IOException("The network path was not found"))));
        Assert.Null(Fault.From(Episode, Failed(new UnauthorizedAccessException())));
        Assert.Null(Fault.From(FaultKind.Recovery, new AggregateException(new IOException())));
        Assert.Null(Fault.FromScan(new IOException()));
        Assert.Equal("IOException", Fault.From(FaultKind.Crash, new IOException())!.What);
    }

    [Fact]
    public async Task A_missing_tool_is_his_to_put_right()
    {
        var error = await Assert.ThrowsAsync<ExternalToolException>(
            () => new ProcessRunner().RunAsync(new ProcessSpec(@"C:\nowhere\HandBrakeCLI.exe", []), default));

        Assert.Equal((ToolTrouble.Missing, "HandBrakeCLI"), (error.Trouble, error.Tool));
        Assert.Null(Fault.From(Episode, Failed(error)));
    }

    [Fact]
    public void A_tool_that_gave_up_is_named_with_its_exit_code()
    {
        var exited = ExternalToolException.Exited("HandBrakeCLI", new ProcessResult(3, "", [Episode + ": bad"]));
        var fault = Fault.From(Episode, Failed(exited))!;

        Assert.Equal((FaultKind.Tool, "exit code 3", "HandBrakeCLI", 2), (fault.Kind, fault.What, fault.Tool, fault.Needed));
        Assert.Null(Fault.FromScan(exited));
    }

    [Fact]
    public void Ffprobe_answering_in_a_new_shape_is_a_fault_in_a_scan_too()
    {
        var error = new ExternalToolException("x", new FormatException()) { Trouble = ToolTrouble.Unreadable, Tool = "ffprobe" };

        Assert.Equal(("unknown answer", 1), (Fault.FromScan(error)!.What, Fault.FromScan(error)!.Needed));
    }

    [Fact]
    public async Task A_slip_is_placed_in_our_own_method_through_async_and_lambdas()
    {
        static async Task Slip()
        {
            await Task.Yield();
            throw new InvalidOperationException(Episode);
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(Slip);
        var ours = Fault.From(FaultKind.Background, new AggregateException(error))!;
        Assert.Equal("InvalidOperationException", ours.What);
        Assert.StartsWith("FaultTests.", ours.Where);
        Assert.DoesNotContain("<", ours.Where);

        var parse = Record.Exception(() => FfprobeParser.Parse("{"));
        Assert.Equal("FfprobeParser.Parse", Fault.From(FaultKind.Background, parse!)!.Where);
    }

    [Fact]
    public void Only_a_file_recovery_could_not_settle_is_a_fault()
    {
        Assert.Null(Fault.From(new RecoveryAction(Episode, RecoveryKind.RolledBack, "x")));
        Assert.Equal(FaultKind.Review, Fault.From(new RecoveryAction(Episode, RecoveryKind.NeedsReview, "x"))!.Kind);
    }
}
