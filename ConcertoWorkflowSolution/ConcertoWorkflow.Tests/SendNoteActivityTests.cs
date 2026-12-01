using System.Net;
using System.Net.Http.Json;
using Dapr.Workflow;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ConcertoWorkflow.Tests;

public class SendNoteActivityTests
{
    private sealed class RecordingHandler(HttpStatusCode status, string body = "") : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri? Uri, PlaybackNote? Payload)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var payload = request.Content is null
                ? null
                : await request.Content.ReadFromJsonAsync<PlaybackNote>(cancellationToken);
            Requests.Add((request.Method, request.RequestUri, payload));
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static SendNoteActivity CreateActivity(RecordingHandler handler) =>
        new(NullLogger<SendNoteActivity>.Instance,
            new HttpClient(handler) { BaseAddress = new Uri("http://note-stream-app") });

    private static Task<bool> Run(SendNoteActivity activity, SendNoteInput input) =>
        activity.RunAsync(Substitute.For<WorkflowActivityContext>(), input);

    [Fact]
    public async Task RunAsync_PostsThePlaybackNoteToSendNoteAndReturnsTrue()
    {
        var handler = new RecordingHandler(HttpStatusCode.Accepted);
        // 1200 bpm: a whole note is 200 ms, so a quarter note is 50 ms.
        var input = new SendNoteInput(new ScoreNote("n1", "C4", "note", "1/4", "1/4"), Bpm: 1200, OverheadMs: 0);

        var result = await Run(CreateActivity(handler), input);

        Assert.True(result);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/sendnote", request.Uri!.AbsolutePath);
        Assert.Equal(new PlaybackNote("n1", "C4", "note", DurationMs: 50, WaitMs: 50), request.Payload);
    }

    [Fact]
    public async Task RunAsync_UsesNoteLengthForDurationAndIntervalForWait()
    {
        var handler = new RecordingHandler(HttpStatusCode.Accepted);
        // Whole note = 200 ms. Length 1/2. = 150 ms, interval 1/8 = 25 ms.
        var input = new SendNoteInput(new ScoreNote("n1", "D4", "note", "1/2.", "1/8"), Bpm: 1200, OverheadMs: 0);

        await Run(CreateActivity(handler), input);

        var payload = Assert.Single(handler.Requests).Payload!;
        Assert.Equal(150, payload.DurationMs);
        Assert.Equal(25, payload.WaitMs);
    }

    [Fact]
    public async Task RunAsync_SubtractsOverheadFromTheWait()
    {
        var handler = new RecordingHandler(HttpStatusCode.Accepted);
        var input = new SendNoteInput(new ScoreNote("n1", "C4", "note", "1/4", "1/4"), Bpm: 1200, OverheadMs: 20);

        await Run(CreateActivity(handler), input);

        var payload = Assert.Single(handler.Requests).Payload!;
        Assert.Equal(50, payload.DurationMs);
        Assert.Equal(30, payload.WaitMs);
    }

    [Fact]
    public async Task RunAsync_NeverSubtractsMoreThanHalfOfTheWait()
    {
        var handler = new RecordingHandler(HttpStatusCode.Accepted);
        var input = new SendNoteInput(new ScoreNote("n1", "C4", "note", "1/4", "1/4"), Bpm: 1200, OverheadMs: 1000);

        await Run(CreateActivity(handler), input);

        Assert.Equal(25, Assert.Single(handler.Requests).Payload!.WaitMs);
    }

    [Fact]
    public async Task RunAsync_RestHasNoWaitWhenIntervalIsZero()
    {
        var handler = new RecordingHandler(HttpStatusCode.Accepted);
        var input = new SendNoteInput(new ScoreNote("r1", "", "rest", "1/4", "0"), Bpm: 1200, OverheadMs: 0);

        await Run(CreateActivity(handler), input);

        var payload = Assert.Single(handler.Requests).Payload!;
        Assert.Equal("rest", payload.Type);
        Assert.Equal(0, payload.WaitMs);
        Assert.Equal(50, payload.DurationMs);
    }

    [Fact]
    public async Task RunAsync_ThrowsWhenNoteStreamAppDoesNotAcceptTheNote()
    {
        var handler = new RecordingHandler(HttpStatusCode.InternalServerError, "nope");
        var input = new SendNoteInput(new ScoreNote("n1", "C4", "note", "1/4", "0"), Bpm: 1200, OverheadMs: 0);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Run(CreateActivity(handler), input));

        Assert.Equal("Failed to send note C4 to note-stream-app: 500 nope", ex.Message);
    }

    [Fact]
    public async Task RunAsync_WithAnInvalidFraction_ThrowsFormatException()
    {
        var handler = new RecordingHandler(HttpStatusCode.Accepted);
        var input = new SendNoteInput(new ScoreNote("n1", "C4", "note", "quarter", "1/4"), Bpm: 120, OverheadMs: 0);

        await Assert.ThrowsAsync<FormatException>(() => Run(CreateActivity(handler), input));
        Assert.Empty(handler.Requests);
    }
}
