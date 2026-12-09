namespace Orchestrator.Service.Domain;

// What the guardrails and the model need to know about the namespace, read just before a plan or an apply.
public sealed record ClusterSnapshot(
    string Namespace,
    IReadOnlyList<DeploymentInfo> Deployments,
    IReadOnlyList<WorkloadInfo> Workloads)
{
    public DeploymentInfo? FindDeployment(string name) =>
        Deployments.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    public WorkloadInfo? FindWorkload(string name) =>
        Workloads.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.Ordinal));
}

// A Deployment the orchestrator manages.
public sealed record DeploymentInfo(
    string Name,
    int DesiredReplicas,
    int ReadyReplicas,
    ContainerResources MainContainer,
    AutoscalingInfo? Autoscaling);

public sealed record AutoscalingInfo(int MinReplicas, int MaxReplicas);

// Every Deployment and StatefulSet of the namespace, managed or not: the namespace-wide rules (a CPU LimitRange,
// a NetworkPolicy's sources) must take them all into account.
public sealed record WorkloadInfo(
    string Name,
    IReadOnlyDictionary<string, string> PodLabels,
    IReadOnlyList<ContainerResources> Containers);

public sealed record ContainerResources(
    string Name,
    string? CpuRequest,
    string? CpuLimit,
    string? MemoryRequest,
    string? MemoryLimit);
