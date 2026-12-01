using Dapr.Workflow;
using NSubstitute;

namespace ConcertoWorkflow.Tests;

public class MeasureLatencyActivityTests
{
    [Fact]
    public async Task RunAsync_ReturnsTheCurrentUtcTime()
    {
        var before = DateTimeOffset.UtcNow;

        var result = await new MeasureLatencyActivity().RunAsync(Substitute.For<WorkflowActivityContext>(), "");

        var after = DateTimeOffset.UtcNow;
        Assert.InRange(result, before, after);
        Assert.Equal(TimeSpan.Zero, result.Offset);
    }
}
