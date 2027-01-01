using ShrinkRay.App.Services;
using ShrinkRay.Core.Diagnostics;

namespace ShrinkRay.App.Tests;

public sealed class FaultsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("shrinkray-env").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("SHRINKRAY_REPORT_TOKEN=abc=1\r\n", "abc=1")]
    [InlineData("# note\nSHRINKRAY_REPORT_TOKEN = \"abc\"", "abc")]
    [InlineData("SHRINKRAY_REPORT_TOKEN=", null)]
    [InlineData("OTHER=abc", null)]
    public void The_token_comes_from_the_data_folder(string text, string? token)
    {
        var env = Path.Combine(_folder, ".env");
        File.WriteAllText(env, text);
        Assert.Equal(token, Faults.TokenIn(env));
        Assert.Null(Faults.TokenIn(env + ".none"));
    }

    [Theory]
    [InlineData("HandBrake 1.11.2\r\n", "1.11.2")]
    [InlineData("ffmpeg version 9.0.1-full_build-www.gyan.dev Copyright (c)", "9.0.1-full_build-www.gyan.dev")]
    [InlineData("nothing", null)]
    public void A_tools_version_is_read_from_its_first_line(string said, string? version) =>
        Assert.Equal(version, Faults.VersionIn(said));

    [Fact]
    public async Task A_test_library_keeps_its_errors_and_files_none()
    {
        var paths = new AppPaths(_folder);
        File.WriteAllText(paths.Env, "SHRINKRAY_REPORT_TOKEN=not-a-token");
        using var faults = Faults.Create(paths, new FileLog(paths.Log));
        faults.Note(Fault.From(FaultKind.Crash, new InvalidOperationException("x")));
        await faults.Idle;
        Assert.Null(faults.Entries.Values.Single().AskedAt);
        Assert.True(File.Exists(paths.Faults));
    }
}
