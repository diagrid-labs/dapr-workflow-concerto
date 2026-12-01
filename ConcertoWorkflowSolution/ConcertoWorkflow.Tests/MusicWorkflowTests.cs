using Dapr.Workflow;
using NSubstitute;

namespace ConcertoWorkflow.Tests;

// Pins what the committed MusicWorkflow does. The committed workflow has no approval event,
// pause, resume or terminate handling in its own code: pause, resume and terminate are
// DaprWorkflowClient calls in Program.cs and the "approve" event is only waited for in the
// MusicWorkflowV6.cs.temp stage, which CI doesn't compile. The AppHost smoke test covers those
// endpoints, and the stages are checked by hand.
public class MusicWorkflowTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static ScoreNote Note(string id, string name) => new(id, name, "note", "1/4", "1/4");

    private static WorkflowContext CreateContext(double stepMs)
    {
        var context = Substitute.For<WorkflowContext>();
        var calls = 0;
        context.CallActivityAsync<DateTimeOffset>(
                Arg.Is(nameof(MeasureLatencyActivity)),
                Arg.Any<object?>(),
                Arg.Any<WorkflowTaskOptions?>())
            .Returns(_ => Task.FromResult(Start.AddMilliseconds(stepMs * calls++)));
        context.CallActivityAsync<bool>(
                Arg.Is(nameof(SendNoteActivity)),
                Arg.Any<object?>(),
                Arg.Any<WorkflowTaskOptions?>())
            .Returns(Task.FromResult(true));
        return context;
    }

    private static List<(string Name, object? Input)> ActivityCalls(WorkflowContext context) =>
        context.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(WorkflowContext.CallActivityAsync))
            .Select(c => ((string)c.GetArguments()[0]!, c.GetArguments()[1]))
            .ToList();

    [Fact]
    public async Task RunAsync_MeasuresLatencyFiveTimesThenSendsEachNoteInOrder()
    {
        var context = CreateContext(stepMs: 100);
        var score = new MusicScore("Demo", 120, 1, [Note("n1", "C4"), Note("n2", "D4"), Note("n3", "E4")]);

        var result = await new MusicWorkflow().RunAsync(context, score);

        Assert.Equal("Demo Completed!", result);

        var calls = ActivityCalls(context);
        Assert.Equal(8, calls.Count);
        Assert.All(calls.Take(5), c =>
        {
            Assert.Equal(nameof(MeasureLatencyActivity), c.Name);
            Assert.Equal("", c.Input);
        });

        var sends = calls.Skip(5).ToList();
        Assert.All(sends, c => Assert.Equal(nameof(SendNoteActivity), c.Name));
        Assert.Equal(
            [score.Notes[0], score.Notes[1], score.Notes[2]],
            sends.Select(c => ((SendNoteInput)c.Input!).Note));
        Assert.All(sends, c =>
        {
            var input = (SendNoteInput)c.Input!;
            Assert.Equal(120, input.Bpm);
            // Five samples 100 ms apart: (400 ms / 4) = 100 ms overhead.
            Assert.Equal(100, input.OverheadMs);
        });
    }

    [Fact]
    public async Task RunAsync_SetsTheMeasuredOverheadAsCustomStatus()
    {
        var context = CreateContext(stepMs: 40);
        var score = new MusicScore("Demo", 120, 1, [Note("n1", "C4")]);

        await new MusicWorkflow().RunAsync(context, score);

        context.Received(1).SetCustomStatus(Arg.Is<object?>(s => s != null && s.ToString()!.Contains("activityOverhead = 40")));
    }

    [Fact]
    public async Task RunAsync_ClampsNegativeOverheadToZero()
    {
        var context = CreateContext(stepMs: -50);
        var score = new MusicScore("Demo", 120, 1, [Note("n1", "C4")]);

        await new MusicWorkflow().RunAsync(context, score);

        var send = ActivityCalls(context).Single(c => c.Name == nameof(SendNoteActivity));
        Assert.Equal(0, ((SendNoteInput)send.Input!).OverheadMs);
    }

    [Fact]
    public async Task RunAsync_TruncatesFractionalOverheadToWholeMilliseconds()
    {
        // Five samples 12.5 ms apart give an average delta of 12.5 ms, truncated to 12.
        var context = CreateContext(stepMs: 12.5);
        var score = new MusicScore("Demo", 120, 1, [Note("n1", "C4")]);

        await new MusicWorkflow().RunAsync(context, score);

        var send = ActivityCalls(context).Single(c => c.Name == nameof(SendNoteActivity));
        Assert.Equal(12, ((SendNoteInput)send.Input!).OverheadMs);
    }

    [Fact]
    public async Task RunAsync_WithoutNotes_OnlyMeasuresLatencyAndCompletes()
    {
        var context = CreateContext(stepMs: 100);
        var score = new MusicScore("Empty", 120, 1, []);

        var result = await new MusicWorkflow().RunAsync(context, score);

        Assert.Equal("Empty Completed!", result);
        var calls = ActivityCalls(context);
        Assert.Equal(5, calls.Count);
        Assert.All(calls, c => Assert.Equal(nameof(MeasureLatencyActivity), c.Name));
    }

    [Fact]
    public async Task RunAsync_IgnoresRepeatsAndNeverContinuesAsNew()
    {
        // The committed workflow plays the score once whatever Repeats says.
        // Repeating is what MusicWorkflowV2.cs.temp adds with ContinueAsNew.
        var context = CreateContext(stepMs: 100);
        var score = new MusicScore("Loop", 120, 3, [Note("n1", "C4")]);

        var result = await new MusicWorkflow().RunAsync(context, score);

        Assert.Equal("Loop Completed!", result);
        Assert.Single(ActivityCalls(context), c => c.Name == nameof(SendNoteActivity));
        context.DidNotReceive().ContinueAsNew(Arg.Any<object?>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task RunAsync_WhenAnActivityFails_TheExceptionReachesTheCaller()
    {
        var context = CreateContext(stepMs: 100);
        context.CallActivityAsync<bool>(
                Arg.Is(nameof(SendNoteActivity)),
                Arg.Any<object?>(),
                Arg.Any<WorkflowTaskOptions?>())
            .Returns<Task<bool>>(_ => throw new InvalidOperationException("boom"));
        var score = new MusicScore("Demo", 120, 1, [Note("n1", "C4"), Note("n2", "D4")]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new MusicWorkflow().RunAsync(context, score));

        // The second note is never sent.
        Assert.Single(ActivityCalls(context), c => c.Name == nameof(SendNoteActivity));
    }
}
