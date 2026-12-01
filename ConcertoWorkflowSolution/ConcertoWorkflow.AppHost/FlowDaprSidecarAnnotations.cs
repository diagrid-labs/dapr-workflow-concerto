using Aspire.Hosting.Eventing;
using Aspire.Hosting.Lifecycle;

namespace ConcertoWorkflow.AppHost;

// note: The Dapr sidecars are separate resources, so WaitFor(statestore) on the projects doesn't
// apply to them. Without this, daprd can start before Valkey accepts connections (for example while
// its image is being pulled) and the workflow engine fails to load its state.
// see: https://gist.github.com/davidfowl/86a7c0fd3e419f5714d0c03c8c1bca3c
class FlowDaprSidecarAnnotations : IDistributedApplicationEventingSubscriber
{
    public Task SubscribeAsync(
        IDistributedApplicationEventing eventing,
        DistributedApplicationExecutionContext executionContext,
        CancellationToken cancellationToken)
    {
        eventing.Subscribe<BeforeStartEvent>((@event, _) =>
        {
            var resources = @event.Model.Resources.ToDictionary(r => r.Name);

            foreach (var sidecar in new[] { "music-app-dapr-cli", "note-stream-app-dapr-cli" })
            {
                resources[sidecar].Annotations.Add(new WaitAnnotation(resources["statestore"], WaitType.WaitUntilHealthy));
            }

            return Task.CompletedTask;
        });

        return Task.CompletedTask;
    }
}
