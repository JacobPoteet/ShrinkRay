using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ShrinkRay.Core.Diagnostics;

namespace ShrinkRay.Core.Tests.Diagnostics;

public sealed class FaultReporterTests : IDisposable
{
    private const string Secret = @"\\server\TV\Some Show\S01E01.mkv";
    private static readonly DateTimeOffset Built = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("shrinkray-faults").FullName;
    private readonly GitHub _hub = new();
    private DateTimeOffset _now = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

    private string File => Path.Combine(_folder, "faults.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private FaultReporter Reporter(string? token = "token", bool files = true) => new(new FaultReporterOptions
    {
        Path = File,
        Version = "0.3.0",
        Built = files ? Built : null,
        Token = () => token,
        ToolVersion = _ => Task.FromResult<string?>("1.11.2"),
        Now = () => _now,
        Http = _hub,
    });

    private static Fault Check(int needed = 1) =>
        new(FaultKind.Check, "duration", "", "HandBrakeCLI", Secret + "\nDuration differs", "at Secret Stack", needed) { EachCounts = true };

    private static Fault Crash(string where = "MainViewModel.Tick") => new(FaultKind.Crash, "NullReferenceException", where, "", Secret, Secret);

    [Fact]
    public async Task One_bug_gets_one_issue_that_names_no_file()
    {
        using var faults = Reporter();
        faults.Note(Check());
        faults.Note(Check());
        await faults.Idle;

        var call = Assert.Single(_hub.Calls);
        Assert.Equal((HttpMethod.Post, FaultReporter.Issues), (call.Method, call.Url));
        Assert.Equal("""["bug","auto-report"]""", call.Body!["labels"]!.ToJsonString());
        Assert.Contains("HandBrakeCLI 1.11.2", (string)call.Body["body"]!);
        Assert.DoesNotContain("Some Show", call.Body.ToJsonString());
        Assert.DoesNotContain("server", call.Body.ToJsonString());
        Assert.DoesNotContain("Secret Stack", call.Body.ToJsonString());
        Assert.Contains("Some Show", System.IO.File.ReadAllText(File));
        Assert.Equal((2, 7), (faults.Entries.Values.Single().Count, faults.Entries.Values.Single().Issue));
    }

    [Fact]
    public async Task The_issue_is_brought_up_to_date_an_hour_later_and_keeps_notes_around_its_table()
    {
        using var faults = Reporter();
        faults.Note(Check());
        await faults.Idle;
        _hub.Issue["body"] = "My note\n" + (string)_hub.Issue["body"]!;
        _now += TimeSpan.FromHours(2);
        faults.Note(Check());
        await faults.Idle;

        Assert.Equal([HttpMethod.Post, HttpMethod.Get, HttpMethod.Patch], _hub.Calls.Select(c => c.Method));
        Assert.StartsWith("My note\n", (string)_hub.Issue["body"]!);
        Assert.Contains("| Seen | 2 times |", (string)_hub.Issue["body"]!);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("token", false)]
    public async Task With_no_token_or_on_a_test_library_it_stays_on_this_pc(string? token, bool files)
    {
        using var faults = Reporter(token, files);
        faults.Note(Check());
        await faults.Idle;

        Assert.Empty(_hub.Calls);
        Assert.Single(faults.Entries);
    }

    [Fact]
    public async Task One_that_a_bad_file_can_cause_waits_for_a_second()
    {
        using var faults = Reporter();
        faults.Note(Check(needed: 2));
        await faults.Idle;
        Assert.Empty(_hub.Calls);

        faults.Note(Check(needed: 2));
        await faults.Idle;
        Assert.Single(_hub.Calls);
    }

    [Fact]
    public async Task A_loop_counts_once_and_a_bad_day_opens_only_so_many()
    {
        using var faults = Reporter();
        for (var i = 0; i < 50; i++)
        {
            faults.Note(Crash());
        }

        Assert.Equal(1, faults.Entries.Values.Single().Count);
        for (var i = 0; i < 10; i++)
        {
            faults.Note(Crash($"Deck.Step{i}"));
        }

        await faults.Idle;
        Assert.Equal(FaultReporter.MaxIssuesADay, _hub.Calls.Count);
    }

    [Fact]
    public async Task A_crash_is_kept_at_once_and_sent_on_the_next_start()
    {
        _hub.Down = true;
        using (var faults = Reporter())
        {
            faults.Note(Crash());
            Assert.Contains("NullReferenceException", System.IO.File.ReadAllText(File));
            await faults.Idle;
        }

        _hub.Down = false;
        _now += TimeSpan.FromHours(2);
        using var next = Reporter();
        next.CatchUp();
        await next.Idle;
        Assert.Equal(7, next.Entries.Values.Single().Issue);
    }

    [Theory]
    [InlineData("completed", "2027-01-01T09:00:00Z", true)]
    [InlineData("completed", "2027-01-01T11:00:00Z", false)]
    [InlineData("not_planned", "2027-01-01T09:00:00Z", false)]
    public async Task A_closed_issue_reopens_only_for_a_build_made_after_it(string reason, string closed, bool reopens)
    {
        using var faults = Reporter();
        faults.Note(Check());
        await faults.Idle;
        (_hub.Issue["state"], _hub.Issue["state_reason"], _hub.Issue["closed_at"]) = ("closed", reason, closed);
        _now += TimeSpan.FromHours(2);
        faults.Note(Check());
        await faults.Idle;

        Assert.Equal(reopens ? "open" : "closed", (string)_hub.Issue["state"]!);
        Assert.Equal(reopens, _hub.Calls.Any(c => c.Url.EndsWith("/comments", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_file_that_cannot_be_read_starts_again_and_one_that_cannot_be_written_stops_nothing()
    {
        System.IO.File.WriteAllText(File, "{");
        using (var faults = Reporter())
        {
            faults.Note(Crash());
            Assert.Single(faults.Entries);
        }

        System.IO.File.Delete(File);
        Directory.CreateDirectory(File);
        using var stuck = Reporter();
        stuck.Note(Crash());
    }

    private sealed class GitHub : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, JsonNode? Body)> Calls { get; } = [];

        public JsonObject Issue { get; } = new() { ["number"] = 7, ["state"] = "open" };

        public bool Down { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down)
            {
                throw new HttpRequestException("No network");
            }

            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            var url = request.RequestUri!.ToString();
            Calls.Add((request.Method, url, body));
            if (body is JsonObject change && !url.EndsWith("/comments", StringComparison.Ordinal))
            {
                foreach (var (name, value) in change)
                {
                    Issue[name] = value?.DeepClone();
                }
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Issue.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }
}
