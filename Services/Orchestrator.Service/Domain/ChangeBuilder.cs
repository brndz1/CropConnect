using System.Globalization;
using k8s;
using k8s.Models;
using Orchestrator.Service.Protos;

namespace Orchestrator.Service.Domain;

public enum ChangeKind
{
    // A strategic merge patch of a Deployment (replicas, resources, a restart).
    PatchDeployment,
    UpsertHorizontalPodAutoscaler,
    DeleteHorizontalPodAutoscaler,
    UpsertLimitRange,
    UpsertNetworkPolicy
}

// One Kubernetes object to apply, and the same object as YAML for the administrator to review.
public sealed record KubernetesChange(string Summary, ChangeKind Kind, string Name, IKubernetesObject Body)
{
    public string Manifest => Kind == ChangeKind.DeleteHorizontalPodAutoscaler
        ? $"# Deleted\n{KubernetesYaml.Serialize(Body)}"
        : KubernetesYaml.Serialize(Body);
}

// Turns an allowed action into the Kubernetes object that carries it out. Deterministic: the model never writes YAML.
public sealed class ChangeBuilder
{
    public const string LimitRangeName = "cropconnect-cpu-limits";
    public const string ChangedByAnnotation = "cropconnect.io/changed-by";
    public const string ChangedByValue = "orchestrator";
    private const string CreatedByLabel = "app.kubernetes.io/created-by";
    private const string CreatedByValue = "cropconnect-orchestrator";

    private readonly TimeProvider _time;

    public ChangeBuilder(TimeProvider time)
    {
        _time = time;
    }

    public KubernetesChange Build(ClusterAction action, ClusterSnapshot cluster) => action.Type switch
    {
        ActionTypes.Scale => Scale(action, cluster),
        ActionTypes.SetResources => Resources(action, cluster),
        ActionTypes.Autoscale => Autoscale(action, cluster),
        ActionTypes.DisableAutoscaling => DisableAutoscaling(action, cluster),
        ActionTypes.LimitNamespaceCpu => NamespaceCpu(action, cluster),
        ActionTypes.RestrictIngress => Ingress(action, cluster),
        ActionTypes.Restart => Restart(action, cluster),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action.Type, "Unknown action.")
    };

    #region Deployments

    private static KubernetesChange Scale(ClusterAction action, ClusterSnapshot cluster)
    {
        var deployment = DeploymentPatch(action.Target, cluster);
        deployment.Spec = new V1DeploymentSpec { Replicas = action.Replicas };

        var current = cluster.FindDeployment(action.Target)!.DesiredReplicas;
        return new KubernetesChange(
            $"Scale {action.Target} from {current} to {action.Replicas} replica(s)",
            ChangeKind.PatchDeployment, action.Target, deployment);
    }

    private static KubernetesChange Resources(ClusterAction action, ClusterSnapshot cluster)
    {
        var container = cluster.FindDeployment(action.Target)!.MainContainer;
        var requests = new Dictionary<string, ResourceQuantity>();
        var limits = new Dictionary<string, ResourceQuantity>();
        var parts = new List<string>();

        Add(requests, "cpu", action.CpuRequest, "CPU request", parts);
        Add(limits, "cpu", action.CpuLimit, "CPU limit", parts);
        Add(requests, "memory", action.MemoryRequest, "memory request", parts);
        Add(limits, "memory", action.MemoryLimit, "memory limit", parts);

        var deployment = DeploymentPatch(action.Target, cluster);
        deployment.Spec = new V1DeploymentSpec
        {
            Template = new V1PodTemplateSpec
            {
                Spec = new V1PodSpec
                {
                    // Strategic merge: the container is matched by name, and only these values change.
                    Containers =
                    [
                        new V1Container
                        {
                            Name = container.Name,
                            Resources = new V1ResourceRequirements
                            {
                                Requests = requests.Count > 0 ? requests : null,
                                Limits = limits.Count > 0 ? limits : null
                            }
                        }
                    ]
                }
            }
        };

        return new KubernetesChange(
            $"Set {string.Join(", ", parts)} of {action.Target} (rolling restart)",
            ChangeKind.PatchDeployment, action.Target, deployment);

        static void Add(Dictionary<string, ResourceQuantity> into, string resource, string value, string label, List<string> parts)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                into[resource] = new ResourceQuantity(value.Trim());
                parts.Add($"{label} {value.Trim()}");
            }
        }
    }

    private KubernetesChange Restart(ClusterAction action, ClusterSnapshot cluster)
    {
        // What `kubectl rollout restart` does: a new template annotation, so the pods are replaced one by one.
        var deployment = DeploymentPatch(action.Target, cluster);
        deployment.Spec = new V1DeploymentSpec
        {
            Template = new V1PodTemplateSpec
            {
                Metadata = new V1ObjectMeta
                {
                    Annotations = new Dictionary<string, string>
                    {
                        ["kubectl.kubernetes.io/restartedAt"] = _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture)
                    }
                }
            }
        };

        return new KubernetesChange($"Restart the pods of {action.Target}, one at a time", ChangeKind.PatchDeployment, action.Target, deployment);
    }

    private static V1Deployment DeploymentPatch(string name, ClusterSnapshot cluster) => new()
    {
        ApiVersion = "apps/v1",
        Kind = "Deployment",
        Metadata = new V1ObjectMeta
        {
            Name = name,
            NamespaceProperty = cluster.Namespace,
            Annotations = new Dictionary<string, string> { [ChangedByAnnotation] = ChangedByValue }
        }
    };

    #endregion

    #region Autoscaling

    private static KubernetesChange Autoscale(ClusterAction action, ClusterSnapshot cluster)
    {
        var hpa = new V2HorizontalPodAutoscaler
        {
            ApiVersion = "autoscaling/v2",
            Kind = "HorizontalPodAutoscaler",
            Metadata = Metadata(action.Target, cluster),
            Spec = new V2HorizontalPodAutoscalerSpec
            {
                ScaleTargetRef = new V2CrossVersionObjectReference { ApiVersion = "apps/v1", Kind = "Deployment", Name = action.Target },
                MinReplicas = action.MinReplicas,
                MaxReplicas = action.MaxReplicas,
                Metrics =
                [
                    new V2MetricSpec
                    {
                        Type = "Resource",
                        Resource = new V2ResourceMetricSource
                        {
                            Name = "cpu",
                            Target = new V2MetricTarget { Type = "Utilization", AverageUtilization = action.CpuUtilization }
                        }
                    }
                ]
            }
        };

        return new KubernetesChange(
            $"Autoscale {action.Target} between {action.MinReplicas} and {action.MaxReplicas} replicas at {action.CpuUtilization}% of its CPU request",
            ChangeKind.UpsertHorizontalPodAutoscaler, action.Target, hpa);
    }

    private static KubernetesChange DisableAutoscaling(ClusterAction action, ClusterSnapshot cluster)
    {
        var hpa = new V2HorizontalPodAutoscaler
        {
            ApiVersion = "autoscaling/v2",
            Kind = "HorizontalPodAutoscaler",
            Metadata = new V1ObjectMeta { Name = action.Target, NamespaceProperty = cluster.Namespace }
        };

        var replicas = cluster.FindDeployment(action.Target)!.DesiredReplicas;
        return new KubernetesChange(
            $"Stop autoscaling {action.Target}; it keeps its current {replicas} replica(s)",
            ChangeKind.DeleteHorizontalPodAutoscaler, action.Target, hpa);
    }

    #endregion

    #region Namespace policies

    private static KubernetesChange NamespaceCpu(ClusterAction action, ClusterSnapshot cluster)
    {
        var limit = new ResourceQuantity(action.CpuLimit.Trim());
        var request = string.IsNullOrWhiteSpace(action.CpuRequest) ? null : new ResourceQuantity(action.CpuRequest.Trim());

        var range = new V1LimitRange
        {
            ApiVersion = "v1",
            Kind = "LimitRange",
            Metadata = Metadata(LimitRangeName, cluster),
            Spec = new V1LimitRangeSpec
            {
                Limits =
                [
                    new V1LimitRangeItem
                    {
                        Type = "Container",
                        Max = new Dictionary<string, ResourceQuantity> { ["cpu"] = limit },
                        DefaultProperty = new Dictionary<string, ResourceQuantity> { ["cpu"] = limit },
                        DefaultRequest = request is null ? null : new Dictionary<string, ResourceQuantity> { ["cpu"] = request }
                    }
                ]
            }
        };

        var summary = $"Limit every container of {cluster.Namespace} to at most {action.CpuLimit} of CPU, and give that limit to containers without one";
        if (request is not null)
        {
            summary += $" (default request {action.CpuRequest})";
        }

        return new KubernetesChange(summary, ChangeKind.UpsertLimitRange, LimitRangeName, range);
    }

    private static KubernetesChange Ingress(ClusterAction action, ClusterSnapshot cluster)
    {
        var target = cluster.FindWorkload(action.Target)!;
        var name = $"{action.Target}-ingress";

        var policy = new V1NetworkPolicy
        {
            ApiVersion = "networking.k8s.io/v1",
            Kind = "NetworkPolicy",
            Metadata = Metadata(name, cluster),
            Spec = new V1NetworkPolicySpec
            {
                PodSelector = new V1LabelSelector { MatchLabels = new Dictionary<string, string>(target.PodLabels) },
                PolicyTypes = ["Ingress"],
                Ingress =
                [
                    new V1NetworkPolicyIngressRule
                    {
                        FromProperty = action.AllowFrom
                            .Select(source => new V1NetworkPolicyPeer
                            {
                                PodSelector = new V1LabelSelector { MatchLabels = new Dictionary<string, string>(cluster.FindWorkload(source)!.PodLabels) }
                            })
                            .ToList()
                    }
                ]
            }
        };

        return new KubernetesChange(
            $"Only let {string.Join(", ", action.AllowFrom)} connect to {action.Target}",
            ChangeKind.UpsertNetworkPolicy, name, policy);
    }

    private static V1ObjectMeta Metadata(string name, ClusterSnapshot cluster) => new()
    {
        Name = name,
        NamespaceProperty = cluster.Namespace,
        Labels = new Dictionary<string, string> { [CreatedByLabel] = CreatedByValue },
        Annotations = new Dictionary<string, string> { [ChangedByAnnotation] = ChangedByValue }
    };

    #endregion
}
