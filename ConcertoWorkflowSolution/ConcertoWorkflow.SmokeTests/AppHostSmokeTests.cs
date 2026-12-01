using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;

namespace ConcertoWorkflow.SmokeTests;

// Starts the whole AppHost (Valkey, music-app and note-stream-app with their Dapr sidecars) and
// needs Docker and an initialized Dapr (dapr init --runtime-version 1.19.2). It uses the fixed
// ports of the demo (5500, 5051 and 16379 for Valkey, which the Dapr state component points at),
// so stop `aspire run` first.
// The test follows the README: start a workflow, pause it, resume it, and wait for it to complete,
// then start another one, approve and terminate it.
public class AppHostSmokeTests(AppHostFixture fixture) : IClassFixture<AppHostFixture>
{
    // The values of WorkflowRuntimeStatus as music-app's musicstatus endpoint serializes them.
    private const int Completed = 1;
    private const int Terminated = 5;
    private const int Suspended = 7;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private record Started(string InstanceId);
    private record Status(bool Exists, int RuntimeStatus);

    private static object Note(int i, string name, string interval = "1/4") =>
        new { id = $"n{i}", noteName = name, type = "note", noteLength = "1/4", interval };

    [Fact]
    public async Task Workflow_can_be_paused_resumed_and_completes_and_every_note_reaches_note_stream_app()
    {
        var ct = TestContext.Current.CancellationToken;
        var musicApp = fixture.MusicApp;

        // Same stream the browser reads. Connect before starting so no note is missed.
        await using var notes = await SseNotes.ConnectAsync(fixture.NoteStreamApp, ct);

        // 60 bpm: every quarter note takes about a second, so five notes leave time to pause.
        var names = new[] { "C4", "D4", "E4", "F4", "G4" };
        var score = new
        {
            title = "Smoke",
            bpm = 60,
            repeats = 1,
            notes = names.Select((n, i) => Note(i + 1, n)).ToArray(),
        };

        var start = await musicApp.PostAsJsonAsync("startmusic", score, ct);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var instanceId = (await start.Content.ReadFromJsonAsync<Started>(Json, ct))!.InstanceId;
        Assert.False(string.IsNullOrWhiteSpace(instanceId));

        await WaitForStatusAsync(musicApp, instanceId, s => s.Exists, "the workflow to exist", ct);

        var pause = await musicApp.PostAsync($"pause/{instanceId}", null, ct);
        Assert.Equal(HttpStatusCode.Accepted, pause.StatusCode);
        await WaitForStatusAsync(musicApp, instanceId, s => s.RuntimeStatus == Suspended, "the workflow to be suspended", ct);

        var resume = await musicApp.PostAsync($"resume/{instanceId}", null, ct);
        Assert.Equal(HttpStatusCode.Accepted, resume.StatusCode);
        await WaitForStatusAsync(musicApp, instanceId, s => s.RuntimeStatus == Completed, "the workflow to complete", ct);

        // Each note goes music-app -> Dapr invoke -> note-stream-app -> SSE, in score order.
        var received = await notes.WaitForNotesAsync(names.Length, TimeSpan.FromSeconds(30), ct);
        Assert.Equal(names, received);
    }

    [Fact]
    public async Task Workflow_can_be_terminated_after_an_approve_event()
    {
        var ct = TestContext.Current.CancellationToken;
        var musicApp = fixture.MusicApp;

        var score = new
        {
            title = "Smoke terminate",
            bpm = 60,
            repeats = 1,
            notes = new[] { Note(1, "C4", "4/1"), Note(2, "D4", "4/1") },
        };

        var start = await musicApp.PostAsJsonAsync("startmusic", score, ct);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var instanceId = (await start.Content.ReadFromJsonAsync<Started>(Json, ct))!.InstanceId;
        await WaitForStatusAsync(musicApp, instanceId, s => s.Exists, "the workflow to exist", ct);

        // The committed workflow doesn't wait for an approval (only MusicWorkflowV6 does),
        // so the event is accepted and has no effect.
        var approve = await musicApp.PostAsync($"approve/{instanceId}/true", null, ct);
        Assert.Equal(HttpStatusCode.Accepted, approve.StatusCode);

        var terminate = await musicApp.PostAsync($"terminate/{instanceId}", null, ct);
        Assert.Equal(HttpStatusCode.Accepted, terminate.StatusCode);
        await WaitForStatusAsync(musicApp, instanceId, s => s.RuntimeStatus == Terminated, "the workflow to be terminated", ct);
    }

    // Polls musicstatus and keeps the last answer, so a failure says what the workflow looked like.
    private static async Task WaitForStatusAsync(HttpClient musicApp, string instanceId, Func<Status, bool> condition, string what, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        string last = "no response yet";
        while (true)
        {
            try
            {
                var response = await musicApp.GetAsync($"musicstatus/{instanceId}", ct);
                var body = await response.Content.ReadAsStringAsync(ct);
                last = $"{(int)response.StatusCode} {body}";
                if (response.IsSuccessStatusCode && condition(JsonSerializer.Deserialize<Status>(body, Json)!))
                {
                    return;
                }
            }
            catch (HttpRequestException ex)
            {
                last = ex.Message;
            }

            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail($"Timed out waiting for {what}. Last status response: {last}");
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }
    }
}

public sealed class AppHostFixture : IAsyncLifetime
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(5);

    // Model names of the resources in AppHost.cs. Every one must be healthy, so a Dapr
    // component that doesn't load (the sidecar exits) fails the run here.
    private static readonly string[] Resources =
        ["statestore", "note-stream-app-dapr-cli", "note-stream-app", "music-app-dapr-cli", "music-app"];

    private DistributedApplication? _app;

    public HttpClient MusicApp { get; private set; } = null!;
    public HttpClient NoteStreamApp { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        // The testing builder randomizes ports by default. The Dapr state component in
        // ConcertoWorkflow.AppHost/Resources points at localhost:16379, so keep the fixed ports.
        var appHost = await DistributedApplicationTestingBuilder.CreateAsync<Projects.ConcertoWorkflow_AppHost>(
            ["DcpPublisher:RandomizePorts=false"], ct);
        _app = await appHost.BuildAsync(ct);
        await _app.StartAsync(ct);

        using var startup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        startup.CancelAfter(StartupTimeout);
        foreach (var resource in Resources)
        {
            try
            {
                await _app.ResourceNotifications.WaitForResourceHealthyAsync(resource, startup.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"Resource '{resource}' was not healthy within {StartupTimeout}.");
            }
        }

        MusicApp = _app.CreateHttpClient("music-app", "http");
        NoteStreamApp = _app.CreateHttpClient("note-stream-app", "http");
        NoteStreamApp.Timeout = Timeout.InfiniteTimeSpan;
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}

// Reads the SSE stream of note-stream-app (the one sketch.js reads) and collects the note names.
internal sealed class SseNotes : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly List<string> _names = [];
    private readonly Task _reader;

    private SseNotes(HttpResponseMessage response, Stream stream)
    {
        _reader = Task.Run(async () =>
        {
            using var _ = response;
            using var sr = new StreamReader(stream);
            var eventType = "";
            try
            {
                while (await sr.ReadLineAsync(_cts.Token) is { } line)
                {
                    if (line.StartsWith("event: ")) eventType = line[7..];
                    else if (line.StartsWith("data: ") && eventType == "note")
                    {
                        using var doc = JsonDocument.Parse(line[6..]);
                        lock (_names) _names.Add(doc.RootElement.GetProperty("NoteName").GetString()!);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    public static async Task<SseNotes> ConnectAsync(HttpClient noteStreamApp, CancellationToken ct)
    {
        var response = await noteStreamApp.GetAsync("sse", HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        return new SseNotes(response, await response.Content.ReadAsStreamAsync(ct));
    }

    public async Task<string[]> WaitForNotesAsync(int count, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            lock (_names)
            {
                if (_names.Count >= count) return [.. _names];
            }
            if (DateTime.UtcNow >= deadline)
            {
                lock (_names) Assert.Fail($"Expected {count} notes on the SSE stream, got {_names.Count}: {string.Join(", ", _names)}");
            }
            await Task.Delay(200, ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        await _reader;
        _cts.Dispose();
    }
}
