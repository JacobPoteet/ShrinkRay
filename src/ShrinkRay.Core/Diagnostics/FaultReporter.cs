using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShrinkRay.Core.Diagnostics;

/// <summary>One bug, however often it was seen.</summary>
public sealed class FaultEntry
{
    public FaultKind Kind { get; set; }
    public string What { get; set; } = "";
    public string Where { get; set; } = "";
    public string Tool { get; set; } = "";
    public string ToolVersion { get; set; } = "";
    public int Count { get; set; }
    public int Needed { get; set; } = 1;
    public string FirstVersion { get; set; } = "";
    public string LastVersion { get; set; } = "";
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }

    /// <summary>The latest messages, newest first. They name shows and shares, so they stay on this PC.</summary>
    public List<string> Messages { get; set; } = [];

    public string Stack { get; set; } = "";
    public int? Issue { get; set; }

    /// <summary>The count the issue last showed.</summary>
    public int Told { get; set; }

    public DateTimeOffset? AskedAt { get; set; }
    public DateTimeOffset? FiledAt { get; set; }
}

public sealed class FaultReporterOptions
{
    /// <summary>Where the entries are kept, <c>faults.json</c> beside the journal.</summary>
    public required string Path { get; init; }

    public required string Version { get; init; }

    /// <summary>When this build was made. Null files nothing: a debug build or a test library.</summary>
    public DateTimeOffset? Built { get; init; }

    /// <summary>Asked at each use, so a token added later counts at once. Null files nothing.</summary>
    public Func<string?> Token { get; init; } = () => null;

    public Func<string, Task<string?>> ToolVersion { get; init; } = _ => Task.FromResult<string?>(null);

    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    public HttpMessageHandler? Http { get; init; }

    public Action<string> Log { get; init; } = _ => { };
}

/// <summary>
/// Keeps ShrinkRay's own errors, one entry per bug, and gives each a GitHub issue when there is a
/// token. The repository is public and the library is not, so an issue holds fixed words, type and
/// method names, versions and counts. Messages and stacks stay in the file;
/// <c>tools/fault.ps1</c> prints them. Nothing here throws or makes a run wait for the network.
/// </summary>
public sealed class FaultReporter : IDisposable
{
    public const string Issues = "https://api.github.com/repos/JacobPoteet/ShrinkRay/issues";
    public const int MaxIssuesADay = 5;
    private const int MaxEntries = 200;
    private const int MaxMessages = 5;
    private const string Start = "<!-- fault:start -->";
    private const string End = "<!-- fault:end -->";

    /// <summary>A crash or a scan can hit one bug a thousand times, and that counts once in this long. Each episode counts.</summary>
    private static readonly TimeSpan Repeat = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Ask = TimeSpan.FromHours(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private readonly FaultReporterOptions _o;
    private readonly HttpClient _http;
    private readonly object _lock = new();
    private readonly Dictionary<string, FaultEntry> _entries;
    private readonly Dictionary<string, DateTimeOffset> _last = [];
    private Task _work = Task.CompletedTask;

    public FaultReporter(FaultReporterOptions options)
    {
        _o = options;
        _http = options.Http is null ? new HttpClient() : new HttpClient(options.Http);
        _http.Timeout = TimeSpan.FromSeconds(10);
        _entries = Load();
    }

    /// <summary>Ends when everything noted so far has been sent or given up on.</summary>
    public Task Idle
    {
        get
        {
            lock (_lock)
            {
                return _work;
            }
        }
    }

    public IReadOnlyDictionary<string, FaultEntry> Entries => _entries;

    /// <summary>
    /// Counts a sighting, on disk before this returns, so one noted by a crash survives it. The
    /// issue follows in the background, or on the next start. Null is ignored.
    /// </summary>
    public void Note(Fault? fault)
    {
        if (fault is null)
        {
            return;
        }

        try
        {
            lock (_lock)
            {
                if (Count(fault) is { } id)
                {
                    Save();
                    Queue(() => TellAsync(id, fault.Tool));
                }
            }
        }
        catch (Exception ex)
        {
            _o.Log($"An error report could not be kept: {ex.Message}");
        }
    }

    /// <summary>Sends what the last run could not: a crash, a network that was down, a token added since.</summary>
    public void CatchUp()
    {
        lock (_lock)
        {
            foreach (var id in _entries.Where(e => e.Value.Issue is null || e.Value.Told < e.Value.Count).Select(e => e.Key).ToList())
            {
                Queue(() => TellAsync(id, ""));
            }
        }
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The id hashes what stays the same between builds: the kind of trouble and the method, never the message.</summary>
    public static string IdOf(Fault fault) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{fault.Tool}|{fault.What}|{fault.Where}")), 0, 4).ToLowerInvariant();

    public static string TitleOf(string id, FaultEntry e) => e.Kind switch
    {
        FaultKind.Check => $"[Auto] Encodes fail the {e.What} check ({id})",
        FaultKind.Tool => $"[Auto] {e.Tool}: {e.What} ({id})",
        FaultKind.Review => $"[Auto] Recovery left a file for review ({id})",
        FaultKind.Settings => $"[Auto] The settings file could not be read ({id})",
        _ => $"[Auto] {e.What} in {(e.Where.Length > 0 ? e.Where : "the app")} ({id})",
    };

    public static string TableOf(FaultEntry e)
    {
        var rows = new List<(string, string)> { ("Effect", EffectOf(e.Kind)) };
        if (e.Tool.Length > 0)
        {
            rows.Add(("Tool", $"{e.Tool} {e.ToolVersion}".TrimEnd()));
        }

        rows.Add((e.Kind == FaultKind.Check ? "Failed check" : "Trouble", e.What));
        if (e.Where.Length > 0)
        {
            rows.Add(("Where", $"`{e.Where}`"));
        }

        rows.Add(("Seen", e.Count == 1 ? "Once" : $"{e.Count.ToString(CultureInfo.InvariantCulture)} times"));
        rows.Add(("First seen", $"{Day(e.FirstSeen)} in v{e.FirstVersion}"));
        rows.Add(("Last seen", $"{Day(e.LastSeen)} in v{e.LastVersion}"));
        return string.Join('\n', [Start, "| | |", "| --- | --- |", .. rows.Select(r => $"| {r.Item1} | {r.Item2} |"), End]);
    }

    public static string BodyOf(string id, FaultEntry e) =>
        $"{TableOf(e)}\n\nShrinkRay filed this. The files it happened to, the message and the stack stay on the PC that hit it; read them there with `tools/fault.ps1 {id}`.\n";

    /// <summary>The body with its table replaced and anyone's notes around it left alone.</summary>
    public static string WithTable(string body, string table)
    {
        var from = body.IndexOf(Start, StringComparison.Ordinal);
        var to = body.IndexOf(End, StringComparison.Ordinal);
        return from < 0 || to < from ? body : body[..from] + table + body[(to + End.Length)..];
    }

    /// <summary>
    /// Whether a closed issue's fix did not hold: this build was made after it was closed as done.
    /// One closed as not planned or a duplicate stays closed.
    /// </summary>
    public static bool CameBack(JsonNode issue, DateTimeOffset built) =>
        (string?)issue["state"] == "closed"
        && (string?)issue["state_reason"] is not ("not_planned" or "duplicate")
        && DateTimeOffset.TryParse((string?)issue["closed_at"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var closed)
        && built > closed;

    private static string EffectOf(FaultKind kind) => kind switch
    {
        FaultKind.Crash => "ShrinkRay hit an error and closed",
        FaultKind.Background => "A background task failed and the deck kept running",
        FaultKind.Episode => "An episode failed on an error nobody planned for",
        FaultKind.Check => "A finished encode failed its checks, so the original stayed",
        FaultKind.Tool => "A tool ShrinkRay depends on did not do its part",
        FaultKind.Recovery => "Recovery could not finish after an interrupted run",
        FaultKind.Review => "Recovery found files in no state it knows, and changed nothing",
        _ => "Settings went back to their defaults",
    };

    private static string Day(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private string? Count(Fault fault)
    {
        var id = IdOf(fault);
        var now = _o.Now();
        if (!fault.EachCounts && _last.TryGetValue(id, out var last) && now - last < Repeat)
        {
            return null;
        }

        _last[id] = now;
        if (!_entries.TryGetValue(id, out var e))
        {
            if (_entries.Count >= MaxEntries)
            {
                // The oldest goes first, and one with an issue after those without.
                _entries.Remove(_entries.OrderBy(x => x.Value.Issue is not null).ThenBy(x => x.Value.LastSeen).First().Key);
            }

            _entries[id] = e = new FaultEntry { FirstSeen = now, FirstVersion = _o.Version };
        }

        (e.Kind, e.What, e.Where, e.Tool, e.Needed) = (fault.Kind, fault.What, fault.Where, fault.Tool, fault.Needed);
        (e.LastSeen, e.LastVersion, e.Stack) = (now, _o.Version, fault.Stack);
        e.Count++;
        e.Messages = [fault.Message, .. e.Messages.Where(m => m != fault.Message).Take(MaxMessages - 1)];
        return id;
    }

    // One thing at a time, so two sightings never open two issues. Called under the lock.
    private void Queue(Func<Task> work)
    {
        var before = _work;
        _work = Task.Run(async () =>
        {
            await before.ConfigureAwait(false);
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _o.Log($"An error report could not be sent: {ex.Message}");
            }
        });
    }

    /// <summary>Opens the entry's issue, or brings it up to date, once an hour at most.</summary>
    private async Task TellAsync(string id, string tool)
    {
        if (tool.Length > 0 && await _o.ToolVersion(tool).ConfigureAwait(false) is { Length: > 0 } version)
        {
            Change(id, e => e.ToolVersion = version);
        }

        var now = _o.Now();
        int? issue;
        string title, body, table;
        int count;
        lock (_lock)
        {
            if (!_entries.TryGetValue(id, out var e) || e.Count < e.Needed || _o.Built is null || _o.Token() is null
                || (e.AskedAt is { } asked && now - asked < Ask)
                || (e.Issue is null && _entries.Values.Count(x => x.FiledAt is { } at && at.UtcDateTime.Date == now.UtcDateTime.Date) >= MaxIssuesADay))
            {
                return;
            }

            // Kept before the call, so a crash at every start cannot ask at every start.
            e.AskedAt = now;
            Save();
            (issue, title, body, table, count) = (e.Issue, TitleOf(id, e), BodyOf(id, e), TableOf(e), e.Count);
        }

        if (issue is null)
        {
            var made = await CallAsync(HttpMethod.Post, Issues, new JsonObject { ["title"] = title, ["body"] = body, ["labels"] = new JsonArray("bug", "auto-report") }).ConfigureAwait(false);
            var number = (int?)made["number"] ?? throw new HttpRequestException("GitHub answered without an issue number.");
            Change(id, e => (e.Issue, e.FiledAt, e.Told) = (number, now, count));
            return;
        }

        var url = $"{Issues}/{issue.Value.ToString(CultureInfo.InvariantCulture)}";
        var current = await CallAsync(HttpMethod.Get, url, null).ConfigureAwait(false);
        var back = CameBack(current, _o.Built.Value);
        if (back || (string?)current["state"] == "open")
        {
            var change = new JsonObject { ["body"] = WithTable((string?)current["body"] ?? "", table) };
            if (back)
            {
                change["state"] = "open";
            }

            await CallAsync(HttpMethod.Patch, url, change).ConfigureAwait(false);
            if (back)
            {
                await CallAsync(HttpMethod.Post, url + "/comments", new JsonObject { ["body"] = $"This came back in v{_o.Version}, a build made after the issue was closed." }).ConfigureAwait(false);
            }
        }

        Change(id, e => e.Told = count);
    }

    private async Task<JsonNode> CallAsync(HttpMethod method, string url, JsonNode? body)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _o.Token());
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("shrinkray");
        request.Content = body is null ? null : JsonContent.Create(body);
        using var response = await _http.SendAsync(request).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<JsonNode>().ConfigureAwait(false) ?? new JsonObject()
            : throw new HttpRequestException($"GitHub answered {(int)response.StatusCode}.");
    }

    private void Change(string id, Action<FaultEntry> change)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(id, out var e))
            {
                change(e);
                Save();
            }
        }
    }

    private Dictionary<string, FaultEntry> Load()
    {
        try
        {
            return File.Exists(_o.Path) ? JsonSerializer.Deserialize<Dictionary<string, FaultEntry>>(File.ReadAllText(_o.Path), Json) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Worth less than a working reporter: start again.
            _o.Log($"The kept errors could not be read, so they start again: {ex.Message}");
            return [];
        }
    }

    private void Save()
    {
        if (Path.GetDirectoryName(_o.Path) is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
        }

        var temp = _o.Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_entries, Json));
        File.Move(temp, _o.Path, overwrite: true);
    }
}
