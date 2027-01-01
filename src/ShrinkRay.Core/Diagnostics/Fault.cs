using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using ShrinkRay.Core.Pipeline;
using ShrinkRay.Core.Processes;
using ShrinkRay.Core.Swap;
using ShrinkRay.Core.Verification;

namespace ShrinkRay.Core.Diagnostics;

/// <summary>What an error meant for the run. <see cref="FaultReporter"/> has the public words for each.</summary>
public enum FaultKind
{
    Crash,
    Background,
    Episode,
    Check,
    Tool,
    Recovery,
    Review,
    Settings,
}

/// <summary>
/// One sighting of an error nobody planned for. The public issue shows <see cref="What"/>,
/// <see cref="Where"/> and <see cref="Tool"/>, so those hold only type names, our own method
/// names and fixed words. <see cref="Message"/> and <see cref="Stack"/> may name a show or a
/// share, and stay on this PC.
/// </summary>
/// <param name="Needed">Sightings before it gets an issue: more than one for what a bad file can also cause.</param>
public sealed partial record Fault(FaultKind Kind, string What, string Where, string Tool, string Message, string Stack, int Needed = 1)
{
    /// <summary>An episode's own failure, which counts each time. Anything else counts once in a while.</summary>
    public bool EachCounts { get; init; }

    /// <summary>
    /// The fault an exception shows, or null for what the deck already explains and the user can
    /// put right: a share or disk that cannot be read or written, a tool that is not there, a cancel.
    /// A crash counts whatever its type.
    /// </summary>
    public static Fault? From(FaultKind kind, Exception exception)
    {
        var ex = Unwrap(exception);
        if (kind is not (FaultKind.Crash or FaultKind.Background)
            && ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return null;
        }

        if (ex is ExternalToolException { Trouble: not ToolTrouble.Other } tool)
        {
            return tool.Trouble switch
            {
                ToolTrouble.Missing => null,
                ToolTrouble.Exited => new Fault(FaultKind.Tool, $"exit code {tool.ExitCode}", "", tool.Tool, ex.Message, ex.ToString(), Needed: 2),
                ToolTrouble.NotStarted => new Fault(FaultKind.Tool, "would not start", "", tool.Tool, ex.Message, ex.ToString()),
                _ => new Fault(FaultKind.Tool, "unknown answer", "", tool.Tool, ex.Message, ex.ToString()),
            };
        }

        return new Fault(kind, ex.GetType().Name, PlaceOf(ex), "", ex.Message, ex.ToString());
    }

    /// <summary>The fault behind an episode that failed, or null when it ended as planned.</summary>
    public static Fault? From(string path, PipelineResult result)
    {
        if (result.Outcome != PipelineOutcome.Failed)
        {
            return null;
        }

        var said = $"{path}\n{result.Message}";
        if (result.Error is { } error)
        {
            return From(FaultKind.Episode, error) is { } fault ? fault with { Message = said, EachCounts = true } : null;
        }

        // HandBrake made the file that failed, so its version is the one to know. A damaged source
        // fails the duration or the decode too, so those need a second file.
        return result.Verification is { Outcome: VerificationOutcome.Fail, FailedChecks: { Count: > 0 } checks }
            ? new Fault(FaultKind.Check, string.Join(", ", checks), "", "HandBrakeCLI", said, "",
                Needed: checks.All(c => c is OutputVerifier.DurationCheck or OutputVerifier.DecodeCheck) ? 2 : 1) { EachCounts = true }
            : null;
    }

    /// <summary>A file recovery could not settle, or null for one it did.</summary>
    public static Fault? From(RecoveryAction action) => action.Kind == RecoveryKind.NeedsReview
        ? new Fault(FaultKind.Review, "needs review", "", "", $"{action.Path}\n{action.Description}", "")
        : null;

    /// <summary>
    /// A file a library scan could not read, or null when ffprobe turned the file down, which says
    /// more about the file than about ShrinkRay.
    /// </summary>
    public static Fault? FromScan(Exception exception) =>
        exception is ExternalToolException { Trouble: ToolTrouble.Exited } ? null : From(FaultKind.Background, exception) is { } fault
            && Unwrap(exception) is not (IOException or UnauthorizedAccessException) ? fault : null;

    private static Exception Unwrap(Exception ex)
    {
        while (ex is AggregateException or TargetInvocationException && ex.InnerException is { } inner)
        {
            ex = inner;
        }

        return ex;
    }

    /// <summary>
    /// The innermost method of ours on the stack, as <c>SwapExecutor.SwapAsync</c>. A release ships
    /// without symbols, so there is no line; a local install's stack has them.
    /// </summary>
    private static string PlaceOf(Exception ex)
    {
        foreach (var frame in new StackTrace(ex).GetFrames())
        {
            if (frame.GetMethod() is not { DeclaringType: { } type } method || type.Namespace?.StartsWith("ShrinkRay", StringComparison.Ordinal) != true)
            {
                continue;
            }

            // An async method or a lambda runs as <Name>d__5.MoveNext or <Name>b__0 in a hidden class.
            var name = method.Name;
            while (type.Name.StartsWith('<') && type.DeclaringType is { } outer)
            {
                name = Hidden().Match(type.Name) is { Success: true } made ? made.Groups[1].Value : name;
                type = outer;
            }

            name = Hidden().Match(name) is { Success: true } lambda ? lambda.Groups[1].Value : name;
            return $"{type.Name.Split('`')[0]}.{name}";
        }

        return "";
    }

    [GeneratedRegex(@"^<(\w+)>")]
    private static partial Regex Hidden();
}
