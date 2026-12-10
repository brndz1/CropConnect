using k8s;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Orchestrator.Service.Kubernetes;

// Ready only while the Kubernetes API answers with the permissions of the orchestrator's Role.
public sealed class KubernetesHealthCheck : IHealthCheck
{
    private readonly IKubernetes _client;
    private readonly KubernetesNamespace _namespace;

    public KubernetesHealthCheck(IKubernetes client, KubernetesNamespace ns)
    {
        _client = client;
        _namespace = ns;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await _client.AppsV1.ListNamespacedDeploymentAsync(_namespace.Name, limit: 1, cancellationToken: cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("The Kubernetes API is not reachable.", exception);
        }
    }
}
