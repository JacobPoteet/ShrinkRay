using System.Text.RegularExpressions;
using ShrinkRay.Core.Diagnostics;
using ShrinkRay.Core.Processes;
using ShrinkRay.Core.Settings;

namespace ShrinkRay.App.Services;

/// <summary>Sets up the error reports for the real app. The demo has none.</summary>
public static partial class Faults
{
    public const string TokenName = "SHRINKRAY_REPORT_TOKEN";

    /// <summary>
    /// Errors are kept in any data folder. Only a release build on the user's own data folder files
    /// them, so a debug run or a test library never opens an issue.
    /// </summary>
    public static FaultReporter Create(AppPaths paths, FileLog log) => new(new FaultReporterOptions
    {
        Path = paths.Faults,
        Version = typeof(Faults).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
        Built = Files(paths) ? BuiltAt(AppContext.BaseDirectory) : null,
        Token = () => TokenIn(paths.Env),
        ToolVersion = tool => VersionAsync(tool, paths),
        Log = log.Write,
    });

    private static bool Files(AppPaths paths)
    {
#if DEBUG
        return false;
#else
        return string.Equals(Path.GetFullPath(paths.DataFolder), Path.GetFullPath(AppPaths.DefaultDataFolder), StringComparison.OrdinalIgnoreCase);
#endif
    }

    /// <summary>When the newest of our assemblies was built. An install keeps the files' times.</summary>
    internal static DateTimeOffset? BuiltAt(string folder) =>
        Directory.GetFiles(folder, "ShrinkRay*.dll").Select(f => (DateTimeOffset?)new DateTimeOffset(File.GetLastWriteTimeUtc(f))).Max();

    /// <summary>The token in the data folder's <c>.env</c>, or in the environment. Null when there is none.</summary>
    internal static string? TokenIn(string env)
    {
        string? token = null;
        try
        {
            token = File.Exists(env)
                ? File.ReadAllLines(env).Select(l => l.Split('=', 2)).FirstOrDefault(p => p.Length == 2 && p[0].Trim() == TokenName)?[1]
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No token then, and the next report looks again.
        }

        token = (token ?? Environment.GetEnvironmentVariable(TokenName))?.Trim().Trim('"');
        return string.IsNullOrEmpty(token) ? null : token;
    }

    private static async Task<string?> VersionAsync(string tool, AppPaths paths)
    {
        var s = Composition.WithResolvedTools(SettingsStore.Load(paths.Settings));
        var (path, argument) = tool switch
        {
            "HandBrakeCLI" => (s.HandBrakeCliPath, "--version"),
            "ffmpeg" => (s.FfmpegPath, "-version"),
            "ffprobe" => (s.FfprobePath, "-version"),
            _ => ("", ""),
        };
        if (path.Length == 0)
        {
            return null;
        }

        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var result = await new ProcessRunner().RunAsync(new ProcessSpec(path, [argument], CaptureStandardOutput: true), patience.Token).ConfigureAwait(false);
            return VersionIn(result.StandardOutput);
        }
        catch (Exception ex) when (ex is ExternalToolException or OperationCanceledException)
        {
            return null;
        }
    }

    internal static string? VersionIn(string output) => VersionLine().Match(output) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"^(?:HandBrake|ff\w+ version) ([\w.+-]{1,40})", RegexOptions.Multiline)]
    private static partial Regex VersionLine();
}
