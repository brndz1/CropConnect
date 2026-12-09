using Orchestrator.Service.Domain;
using Orchestrator.Service.Kubernetes;
using Orchestrator.Service.Protos;

namespace Orchestrator.Service.Tests;

// A small namespace like the Helm release: orders autoscaled, farms fixed, the orchestrator protected.
internal static class TestCluster
{
    public static ClusterSnapshot Snapshot() => new(
        "cropconnect",
        [
            new DeploymentInfo("farms-service", 1, 1, new ContainerResources("farms-service", "50m", "500m", "160Mi", "400Mi"), null),
            new DeploymentInfo("orders-service", 2, 2, new ContainerResources("orders-service", "50m", "500m", "160Mi", "400Mi"), new AutoscalingInfo(1, 3)),
            new DeploymentInfo("web", 1, 1, new ContainerResources("web", "10m", null, "16Mi", "64Mi"), null),
            new DeploymentInfo("orchestrator-service", 1, 1, new ContainerResources("orchestrator-service", "20m", "300m", "128Mi", "256Mi"), null)
        ],
        [
            Workload("api-gateway", ("api-gateway", "500m")),
            Workload("farms-service", ("farms-service", "500m")),
            Workload("orders-service", ("orders-service", "500m")),
            Workload("postgres", ("postgres", null)),
            Workload("web", ("web", null)),
            Workload("orchestrator-service", ("orchestrator-service", "300m"))
        ]);

    private static WorkloadInfo Workload(string name, params (string Container, string? CpuLimit)[] containers) => new(
        name,
        new Dictionary<string, string> { ["app.kubernetes.io/name"] = name, ["app.kubernetes.io/instance"] = "cropconnect" },
        containers.Select(c => new ContainerResources(c.Container, "50m", c.CpuLimit, "128Mi", "512Mi")).ToList());

    public static GuardrailOptions Limits() => new();

    public static ClusterAction Scale(string target, int replicas) => new() { Type = ActionTypes.Scale, Target = target, Replicas = replicas };
}

internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal sealed class FakeCluster(ClusterSnapshot snapshot) : ICluster
{
    public List<(KubernetesChange Change, bool DryRun)> Calls { get; } = [];

    public string? RejectSummaryContaining { get; init; }

    public Task<ClusterSnapshot> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(snapshot);

    public Task ApplyAsync(KubernetesChange change, bool dryRun, CancellationToken cancellationToken)
    {
        Calls.Add((change, dryRun));

        if (RejectSummaryContaining is not null && change.Summary.Contains(RejectSummaryContaining))
        {
            throw new ClusterRejectedException("Kubernetes refused it.", new Exception());
        }

        return Task.CompletedTask;
    }
}
