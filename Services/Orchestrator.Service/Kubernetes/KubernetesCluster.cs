using System.Net;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Options;
using Orchestrator.Service.Domain;

namespace Orchestrator.Service.Kubernetes;

public interface ICluster
{
    Task<ClusterSnapshot> ReadAsync(CancellationToken cancellationToken);

    // dryRun: the API server validates the change (admission included) and stores nothing.
    Task ApplyAsync(KubernetesChange change, bool dryRun, CancellationToken cancellationToken);
}

public sealed class ClusterRejectedException(string message, Exception inner) : Exception(message, inner);

// The cluster through the official Kubernetes client, limited to one namespace (and the Role allows no more).
public sealed class KubernetesCluster : ICluster
{
    private const string DryRunAll = "All";
    private const string FieldManager = "cropconnect-orchestrator";

    private readonly IKubernetes _client;
    private readonly OrchestratorOptions _options;

    public KubernetesCluster(IKubernetes client, IOptions<OrchestratorOptions> options, KubernetesNamespace ns)
    {
        _client = client;
        _options = options.Value;
        Namespace = ns.Name;
    }

    public string Namespace { get; }

    #region Read

    public async Task<ClusterSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var managed = await _client.AppsV1.ListNamespacedDeploymentAsync(Namespace, labelSelector: _options.ManagedSelector, cancellationToken: cancellationToken);
        var deployments = await _client.AppsV1.ListNamespacedDeploymentAsync(Namespace, cancellationToken: cancellationToken);
        var statefulSets = await _client.AppsV1.ListNamespacedStatefulSetAsync(Namespace, cancellationToken: cancellationToken);
        var autoscalers = await _client.AutoscalingV2.ListNamespacedHorizontalPodAutoscalerAsync(Namespace, cancellationToken: cancellationToken);

        var autoscaled = autoscalers.Items
            .Where(h => h.Spec.ScaleTargetRef.Kind == "Deployment")
            .GroupBy(h => h.Spec.ScaleTargetRef.Name)
            .ToDictionary(g => g.Key, g => g.First());

        var managedDeployments = managed.Items
            .OrderBy(d => d.Metadata.Name, StringComparer.Ordinal)
            .Select(d => new DeploymentInfo(
                d.Metadata.Name,
                d.Spec.Replicas ?? 1,
                d.Status?.ReadyReplicas ?? 0,
                ToResources(MainContainer(d)),
                autoscaled.TryGetValue(d.Metadata.Name, out var hpa) ? new AutoscalingInfo(hpa.Spec.MinReplicas ?? 1, hpa.Spec.MaxReplicas) : null))
            .ToList();

        var workloads = deployments.Items.Select(d => ToWorkload(d.Metadata.Name, d.Spec.Selector, d.Spec.Template))
            .Concat(statefulSets.Items.Select(s => ToWorkload(s.Metadata.Name, s.Spec.Selector, s.Spec.Template)))
            .OrderBy(w => w.Name, StringComparer.Ordinal)
            .ToList();

        return new ClusterSnapshot(Namespace, managedDeployments, workloads);
    }

    // The container named after the Deployment, or the first one.
    private static V1Container MainContainer(V1Deployment deployment) =>
        deployment.Spec.Template.Spec.Containers.FirstOrDefault(c => c.Name == deployment.Metadata.Name)
        ?? deployment.Spec.Template.Spec.Containers[0];

    // The selector's labels pick exactly the workload's pods, so a NetworkPolicy can use them.
    private static WorkloadInfo ToWorkload(string name, V1LabelSelector selector, V1PodTemplateSpec template) => new(
        name,
        new Dictionary<string, string>(selector.MatchLabels ?? new Dictionary<string, string>()),
        template.Spec.Containers.Select(ToResources).ToList());

    private static ContainerResources ToResources(V1Container container)
    {
        var requests = container.Resources?.Requests;
        var limits = container.Resources?.Limits;

        return new ContainerResources(
            container.Name,
            Value(requests, "cpu"),
            Value(limits, "cpu"),
            Value(requests, "memory"),
            Value(limits, "memory"));

        static string? Value(IDictionary<string, ResourceQuantity>? values, string resource) =>
            values is not null && values.TryGetValue(resource, out var quantity) ? quantity.ToString() : null;
    }

    #endregion

    #region Apply

    public async Task ApplyAsync(KubernetesChange change, bool dryRun, CancellationToken cancellationToken)
    {
        var dry = dryRun ? DryRunAll : null;

        try
        {
            switch (change.Kind)
            {
                case ChangeKind.PatchDeployment:
                    await _client.AppsV1.PatchNamespacedDeploymentAsync(
                        new V1Patch(KubernetesJson.Serialize(change.Body), V1Patch.PatchType.StrategicMergePatch),
                        change.Name, Namespace, dryRun: dry, fieldManager: FieldManager, cancellationToken: cancellationToken);
                    break;

                case ChangeKind.UpsertHorizontalPodAutoscaler:
                    await UpsertAsync(
                        (V2HorizontalPodAutoscaler)change.Body,
                        ct => _client.AutoscalingV2.ReadNamespacedHorizontalPodAutoscalerAsync(change.Name, Namespace, cancellationToken: ct),
                        (body, ct) => _client.AutoscalingV2.CreateNamespacedHorizontalPodAutoscalerAsync(body, Namespace, dryRun: dry, fieldManager: FieldManager, cancellationToken: ct),
                        (body, ct) => _client.AutoscalingV2.ReplaceNamespacedHorizontalPodAutoscalerAsync(body, change.Name, Namespace, dryRun: dry, fieldManager: FieldManager, cancellationToken: ct),
                        cancellationToken);
                    break;

                case ChangeKind.DeleteHorizontalPodAutoscaler:
                    await _client.AutoscalingV2.DeleteNamespacedHorizontalPodAutoscalerAsync(change.Name, Namespace, dryRun: dry, cancellationToken: cancellationToken);
                    break;

                case ChangeKind.UpsertLimitRange:
                    await UpsertAsync(
                        (V1LimitRange)change.Body,
                        ct => _client.CoreV1.ReadNamespacedLimitRangeAsync(change.Name, Namespace, cancellationToken: ct),
                        (body, ct) => _client.CoreV1.CreateNamespacedLimitRangeAsync(body, Namespace, dryRun: dry, fieldManager: FieldManager, cancellationToken: ct),
                        (body, ct) => _client.CoreV1.ReplaceNamespacedLimitRangeAsync(body, change.Name, Namespace, dryRun: dry, fieldManager: FieldManager, cancellationToken: ct),
                        cancellationToken);
                    break;

                case ChangeKind.UpsertNetworkPolicy:
                    await UpsertAsync(
                        (V1NetworkPolicy)change.Body,
                        ct => _client.NetworkingV1.ReadNamespacedNetworkPolicyAsync(change.Name, Namespace, cancellationToken: ct),
                        (body, ct) => _client.NetworkingV1.CreateNamespacedNetworkPolicyAsync(body, Namespace, dryRun: dry, fieldManager: FieldManager, cancellationToken: ct),
                        (body, ct) => _client.NetworkingV1.ReplaceNamespacedNetworkPolicyAsync(body, change.Name, Namespace, dryRun: dry, fieldManager: FieldManager, cancellationToken: ct),
                        cancellationToken);
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(change), change.Kind, "Unknown change.");
            }
        }
        catch (HttpOperationException exception) when (exception.Response.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            var detail = TryReadMessage(exception.Response.Content) ?? exception.Message;
            throw new ClusterRejectedException($"Kubernetes refused \"{change.Summary}\": {detail}", exception);
        }
    }

    // Create the object, or replace the one there; the existing metadata (labels of the Helm release, the version
    // the API server needs for a replace) is kept and the new labels and annotations are added to it.
    private static async Task UpsertAsync<T>(
        T desired,
        Func<CancellationToken, Task<T>> read,
        Func<T, CancellationToken, Task<T>> create,
        Func<T, CancellationToken, Task<T>> replace,
        CancellationToken cancellationToken)
        where T : class, IKubernetesObject<V1ObjectMeta>
    {
        T? existing;
        try
        {
            existing = await read(cancellationToken);
        }
        catch (HttpOperationException exception) when (exception.Response.StatusCode == HttpStatusCode.NotFound)
        {
            existing = null;
        }

        if (existing is null)
        {
            await create(desired, cancellationToken);
            return;
        }

        var metadata = existing.Metadata;
        metadata.Labels ??= new Dictionary<string, string>();
        metadata.Annotations ??= new Dictionary<string, string>();
        foreach (var (key, value) in desired.Metadata.Labels ?? new Dictionary<string, string>())
        {
            metadata.Labels[key] = value;
        }

        foreach (var (key, value) in desired.Metadata.Annotations ?? new Dictionary<string, string>())
        {
            metadata.Annotations[key] = value;
        }

        desired.Metadata = metadata;
        await replace(desired, cancellationToken);
    }

    private static string? TryReadMessage(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        try
        {
            return KubernetesJson.Deserialize<V1Status>(content)?.Message;
        }
        catch (Exception)
        {
            return null;
        }
    }

    #endregion
}

// The namespace the orchestrator works in: the pod's own inside the cluster.
public sealed record KubernetesNamespace(string Name);

public static class KubernetesServiceCollectionExtensions
{
    public static IServiceCollection AddKubernetesCluster(this IServiceCollection services)
    {
        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptions<OrchestratorOptions>>().Value;
            return Configuration(options);
        });
        services.AddSingleton<IKubernetes>(provider => new k8s.Kubernetes(provider.GetRequiredService<KubernetesClientConfiguration>()));
        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptions<OrchestratorOptions>>().Value;
            var config = provider.GetRequiredService<KubernetesClientConfiguration>();
            var name = !string.IsNullOrWhiteSpace(options.Namespace) ? options.Namespace : config.Namespace;
            return new KubernetesNamespace(string.IsNullOrWhiteSpace(name)
                ? throw new InvalidOperationException("Orchestrator:Namespace is not configured.")
                : name);
        });
        services.AddSingleton<ICluster, KubernetesCluster>();

        return services;
    }

    private static KubernetesClientConfiguration Configuration(OrchestratorOptions options)
    {
        if (KubernetesClientConfiguration.IsInCluster())
        {
            return KubernetesClientConfiguration.InClusterConfig();
        }

        // Outside the cluster only a context named on purpose (e.g. minikube), never whatever kubectl points at.
        if (string.IsNullOrWhiteSpace(options.KubeContext) || string.IsNullOrWhiteSpace(options.Namespace))
        {
            throw new InvalidOperationException(
                "Outside a cluster the orchestrator needs Orchestrator:KubeContext and Orchestrator:Namespace (e.g. minikube and cropconnect).");
        }

        return KubernetesClientConfiguration.BuildConfigFromConfigFile(currentContext: options.KubeContext);
    }
}
