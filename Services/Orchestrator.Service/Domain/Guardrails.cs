using Orchestrator.Service.Protos;

namespace Orchestrator.Service.Domain;

// The policy every action must meet before it reaches the cluster: the model only proposes, these rules decide.
// They run on Plan, to show the administrator what would be refused, and again on Apply, since the actions then
// come back from the client.
public sealed class Guardrails
{
    private readonly GuardrailOptions _options;
    private readonly decimal _maxCpuLimit;
    private readonly decimal _maxMemoryLimit;
    private readonly decimal _minMemoryLimit;

    public Guardrails(GuardrailOptions options)
    {
        _options = options;
        _maxCpuLimit = Quantities.Parse(options.MaxCpuLimit);
        _maxMemoryLimit = Quantities.Parse(options.MaxMemoryLimit);
        _minMemoryLimit = Quantities.Parse(options.MinMemoryLimit);
    }

    #region Plan

    // The violations of each action, in order; an empty list means the action is allowed.
    public IReadOnlyList<IReadOnlyList<string>> Check(IReadOnlyList<ClusterAction> actions, ClusterSnapshot cluster)
    {
        var results = new List<IReadOnlyList<string>>(actions.Count);

        for (var i = 0; i < actions.Count; i++)
        {
            var violations = Check(actions[i], cluster).ToList();

            if (i >= _options.MaxActions)
            {
                violations.Add($"At most {_options.MaxActions} changes per instruction.");
            }

            results.Add(violations);

            // The next actions are checked on the cluster as this one leaves it (disable autoscaling, then scale).
            if (violations.Count == 0)
            {
                cluster = After(actions[i], cluster);
            }
        }

        return results;
    }

    // The effect of an allowed action on what the guardrails look at.
    internal static ClusterSnapshot After(ClusterAction action, ClusterSnapshot cluster)
    {
        var deployment = cluster.FindDeployment(action.Target);
        if (deployment is null)
        {
            return cluster;
        }

        var updated = action.Type switch
        {
            ActionTypes.DisableAutoscaling => deployment with { Autoscaling = null },
            ActionTypes.Autoscale => deployment with { Autoscaling = new AutoscalingInfo(action.MinReplicas, action.MaxReplicas) },
            ActionTypes.Scale => deployment with { DesiredReplicas = action.Replicas },
            ActionTypes.SetResources => deployment with
            {
                MainContainer = deployment.MainContainer with
                {
                    CpuRequest = Or(action.CpuRequest, deployment.MainContainer.CpuRequest),
                    CpuLimit = Or(action.CpuLimit, deployment.MainContainer.CpuLimit),
                    MemoryRequest = Or(action.MemoryRequest, deployment.MainContainer.MemoryRequest),
                    MemoryLimit = Or(action.MemoryLimit, deployment.MainContainer.MemoryLimit)
                }
            },
            _ => deployment
        };

        return cluster with { Deployments = cluster.Deployments.Select(d => d.Name == deployment.Name ? updated : d).ToList() };

        static string? Or(string requested, string? current) => string.IsNullOrWhiteSpace(requested) ? current : requested;
    }

    #endregion

    #region One action

    public IEnumerable<string> Check(ClusterAction action, ClusterSnapshot cluster)
    {
        if (!ActionTypes.All.Contains(action.Type))
        {
            yield return $"'{action.Type}' is not a change the orchestrator can make.";
            yield break;
        }

        DeploymentInfo? deployment = null;

        if (ActionTypes.TargetsDeployment(action.Type))
        {
            if (string.IsNullOrWhiteSpace(action.Target))
            {
                yield return "No Deployment was named.";
                yield break;
            }

            if (_options.ProtectedDeployments.Contains(action.Target))
            {
                yield return $"{action.Target} is protected: the orchestrator never changes it.";
                yield break;
            }

            deployment = cluster.FindDeployment(action.Target);

            if (deployment is null)
            {
                yield return $"There is no Deployment called '{action.Target}' that the orchestrator manages in {cluster.Namespace}.";
                yield break;
            }
        }

        var violations = action.Type switch
        {
            ActionTypes.Scale => CheckScale(action, deployment!),
            ActionTypes.SetResources => CheckResources(action, deployment!),
            ActionTypes.Autoscale => CheckAutoscale(action, deployment!),
            ActionTypes.DisableAutoscaling => CheckDisableAutoscaling(deployment!),
            ActionTypes.LimitNamespaceCpu => CheckNamespaceCpu(action, cluster),
            ActionTypes.RestrictIngress => CheckIngress(action, cluster),
            _ => []
        };

        foreach (var violation in violations)
        {
            yield return violation;
        }
    }

    private IEnumerable<string> CheckScale(ClusterAction action, DeploymentInfo deployment)
    {
        if (!action.HasReplicas)
        {
            yield return "The number of replicas is missing.";
            yield break;
        }

        foreach (var violation in CheckReplicaRange(action.Replicas, "The number of replicas"))
        {
            yield return violation;
        }

        // The HorizontalPodAutoscaler would undo it within seconds.
        if (deployment.Autoscaling is { } hpa)
        {
            yield return $"{deployment.Name} is autoscaled between {hpa.MinReplicas} and {hpa.MaxReplicas} replicas: change the autoscaling, or disable it first.";
        }
    }

    private IEnumerable<string> CheckResources(ClusterAction action, DeploymentInfo deployment)
    {
        var fields = new[] { action.CpuRequest, action.CpuLimit, action.MemoryRequest, action.MemoryLimit };

        if (fields.All(string.IsNullOrWhiteSpace))
        {
            yield return "No CPU or memory value was given.";
            yield break;
        }

        // The values that would be in force: the new ones, or the current ones where none is given.
        var current = deployment.MainContainer;
        var cpuRequest = Pick(action.CpuRequest, current.CpuRequest, "CPU request", out var cpuRequestError);
        var cpuLimit = Pick(action.CpuLimit, current.CpuLimit, "CPU limit", out var cpuLimitError);
        var memoryRequest = Pick(action.MemoryRequest, current.MemoryRequest, "memory request", out var memoryRequestError);
        var memoryLimit = Pick(action.MemoryLimit, current.MemoryLimit, "memory limit", out var memoryLimitError);

        var errors = new[] { cpuRequestError, cpuLimitError, memoryRequestError, memoryLimitError }.OfType<string>().ToList();
        if (errors.Count > 0)
        {
            foreach (var error in errors)
            {
                yield return error;
            }

            yield break;
        }

        if (cpuLimit is null)
        {
            yield return $"Every container needs a CPU limit (at most {_options.MaxCpuLimit}).";
        }
        else if (cpuLimit > _maxCpuLimit)
        {
            yield return $"A CPU limit of {action.CpuLimit} is above the maximum of {_options.MaxCpuLimit}.";
        }

        if (memoryLimit is null)
        {
            yield return $"Every container needs a memory limit (at most {_options.MaxMemoryLimit}).";
        }
        else if (memoryLimit > _maxMemoryLimit)
        {
            yield return $"A memory limit of {action.MemoryLimit} is above the maximum of {_options.MaxMemoryLimit}.";
        }
        else if (memoryLimit < _minMemoryLimit)
        {
            yield return $"A memory limit below {_options.MinMemoryLimit} would not let the service start.";
        }

        if (cpuRequest is 0 || memoryRequest is 0)
        {
            yield return "Requests must be above zero, or the scheduler can't place the pods sensibly.";
        }

        if (cpuRequest > cpuLimit)
        {
            yield return "The CPU request can't be above the CPU limit.";
        }

        if (memoryRequest > memoryLimit)
        {
            yield return "The memory request can't be above the memory limit.";
        }
    }

    private IEnumerable<string> CheckAutoscale(ClusterAction action, DeploymentInfo deployment)
    {
        if (!action.HasMinReplicas || !action.HasMaxReplicas)
        {
            yield return "The minimum and the maximum number of replicas are both needed.";
            yield break;
        }

        foreach (var violation in CheckReplicaRange(action.MinReplicas, "The minimum").Concat(CheckReplicaRange(action.MaxReplicas, "The maximum")))
        {
            yield return violation;
        }

        if (action.MinReplicas > action.MaxReplicas)
        {
            yield return "The minimum number of replicas can't be above the maximum.";
        }

        if (!action.HasCpuUtilization || action.CpuUtilization < _options.MinCpuUtilization || action.CpuUtilization > _options.MaxCpuUtilization)
        {
            yield return $"The CPU target must be between {_options.MinCpuUtilization}% and {_options.MaxCpuUtilization}% of the CPU request.";
        }

        if (!Quantities.TryParse(deployment.MainContainer.CpuRequest, out var request) || request == 0)
        {
            yield return $"{deployment.Name} has no CPU request, so a CPU percentage means nothing: set its resources first.";
        }
    }

    private static IEnumerable<string> CheckDisableAutoscaling(DeploymentInfo deployment)
    {
        if (deployment.Autoscaling is null)
        {
            yield return $"{deployment.Name} is not autoscaled.";
        }
    }

    // A LimitRange applies to every new pod of the namespace, so it must not reject the pods already there.
    private IEnumerable<string> CheckNamespaceCpu(ClusterAction action, ClusterSnapshot cluster)
    {
        if (!Quantities.TryParse(action.CpuLimit, out var limit) || limit == 0)
        {
            yield return "The CPU limit of the namespace is missing or is not a CPU quantity (e.g. 500m or 1).";
            yield break;
        }

        if (limit > _maxCpuLimit)
        {
            yield return $"A CPU limit of {action.CpuLimit} is above the maximum of {_options.MaxCpuLimit}.";
        }

        if (!string.IsNullOrWhiteSpace(action.CpuRequest))
        {
            if (!Quantities.TryParse(action.CpuRequest, out var request) || request == 0)
            {
                yield return $"'{action.CpuRequest}' is not a CPU quantity.";
                yield break;
            }

            if (request > limit)
            {
                yield return "The default CPU request can't be above the CPU limit.";
            }
        }

        foreach (var workload in cluster.Workloads)
        {
            foreach (var container in workload.Containers)
            {
                if (Quantities.TryParse(container.CpuLimit, out var current) && current > limit)
                {
                    yield return $"{workload.Name} has a CPU limit of {container.CpuLimit}, above {action.CpuLimit}: its next pods would be rejected. Lower it first.";
                }

                // Without a limit of its own the container gets the default limit, which must not be below its request.
                if (container.CpuLimit is null && Quantities.TryParse(container.CpuRequest, out var ownRequest) && ownRequest > limit)
                {
                    yield return $"{workload.Name} requests {container.CpuRequest} of CPU, above the default limit of {action.CpuLimit}: its next pods would be rejected.";
                }
            }
        }
    }

    private IEnumerable<string> CheckIngress(ClusterAction action, ClusterSnapshot cluster)
    {
        if (_options.EntryPoints.Contains(action.Target))
        {
            yield return $"{action.Target} is the entry point from outside the cluster: restricting it to other pods would take the platform offline.";
        }

        if (action.AllowFrom.Count == 0)
        {
            yield return "Name at least one component that may still connect: an empty list would cut the service off.";
        }

        foreach (var source in action.AllowFrom)
        {
            if (cluster.FindWorkload(source) is null)
            {
                yield return $"There is no component called '{source}' in {cluster.Namespace}.";
            }
        }
    }

    #endregion

    #region Helpers

    private IEnumerable<string> CheckReplicaRange(int replicas, string what)
    {
        if (replicas < _options.MinReplicas)
        {
            yield return $"{what} must be at least {_options.MinReplicas} replica(s).";
        }

        if (replicas > _options.MaxReplicas)
        {
            yield return $"{what} must be at most {_options.MaxReplicas} replicas.";
        }
    }

    private static decimal? Pick(string requested, string? current, string what, out string? error)
    {
        error = null;
        var text = string.IsNullOrWhiteSpace(requested) ? current : requested;

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (Quantities.TryParse(text, out var value))
        {
            return value;
        }

        error = $"'{text}' is not a valid {what}.";
        return null;
    }

    #endregion
}
