using Microsoft.Extensions.Options;
using Orchestrator.Service.Kubernetes;
using Orchestrator.Service.Language;
using Orchestrator.Service.Protos;

namespace Orchestrator.Service.Domain;

public sealed class PolicyViolationException(string message) : Exception(message);

// Instruction → model → actions → guardrails → Kubernetes objects; and, once the administrator agrees, the same
// actions checked again and applied: first all of them as a server-side dry run, then for real.
public sealed class OrchestratorEngine
{
    public const int MaxInstructionLength = 500;

    private readonly ICluster _cluster;
    private readonly IInstructionInterpreter _interpreter;
    private readonly Guardrails _guardrails;
    private readonly ChangeBuilder _changes;
    private readonly OrchestratorOptions _options;
    private readonly ILogger<OrchestratorEngine> _logger;

    public OrchestratorEngine(
        ICluster cluster,
        IInstructionInterpreter interpreter,
        Guardrails guardrails,
        ChangeBuilder changes,
        IOptions<OrchestratorOptions> options,
        ILogger<OrchestratorEngine> logger)
    {
        _cluster = cluster;
        _interpreter = interpreter;
        _guardrails = guardrails;
        _changes = changes;
        _options = options.Value;
        _logger = logger;
    }

    #region State

    public async Task<ClusterStateResponse> GetStateAsync(CancellationToken cancellationToken)
    {
        var cluster = await _cluster.ReadAsync(cancellationToken);
        var limits = _options.Guardrails;

        var response = new ClusterStateResponse
        {
            Namespace = cluster.Namespace,
            Limits = new GuardrailLimits
            {
                MinReplicas = limits.MinReplicas,
                MaxReplicas = limits.MaxReplicas,
                MaxCpuLimit = limits.MaxCpuLimit,
                MaxMemoryLimit = limits.MaxMemoryLimit,
                MinMemoryLimit = limits.MinMemoryLimit,
                MaxActions = limits.MaxActions
            }
        };

        foreach (var deployment in cluster.Deployments)
        {
            var state = new DeploymentState
            {
                Name = deployment.Name,
                DesiredReplicas = deployment.DesiredReplicas,
                ReadyReplicas = deployment.ReadyReplicas,
                CpuRequest = deployment.MainContainer.CpuRequest ?? "",
                CpuLimit = deployment.MainContainer.CpuLimit ?? "",
                MemoryRequest = deployment.MainContainer.MemoryRequest ?? "",
                MemoryLimit = deployment.MainContainer.MemoryLimit ?? "",
                Protected = limits.ProtectedDeployments.Contains(deployment.Name)
            };

            if (deployment.Autoscaling is { } hpa)
            {
                state.AutoscalingMinReplicas = hpa.MinReplicas;
                state.AutoscalingMaxReplicas = hpa.MaxReplicas;
            }

            response.Deployments.Add(state);
        }

        return response;
    }

    #endregion

    #region Plan

    public async Task<PlanResponse> PlanAsync(string instruction, CancellationToken cancellationToken)
    {
        instruction = instruction.Trim();
        if (instruction.Length == 0)
        {
            throw new ArgumentException("Write what you want to change.");
        }

        if (instruction.Length > MaxInstructionLength)
        {
            throw new ArgumentException($"Keep the instruction under {MaxInstructionLength} characters.");
        }

        var cluster = await _cluster.ReadAsync(cancellationToken);
        var interpretation = await _interpreter.InterpretAsync(instruction, cluster, cancellationToken);
        var verdicts = _guardrails.Check(interpretation.Actions, cluster);

        var response = new PlanResponse { Interpretation = interpretation.Text, Model = _interpreter.Model };

        for (var i = 0; i < interpretation.Actions.Count; i++)
        {
            var action = interpretation.Actions[i];
            var planned = new PlannedAction { Action = action };
            planned.Violations.AddRange(verdicts[i]);

            // An action that names nothing real has no object to show.
            if (verdicts[i].Count == 0 || CanDescribe(action, cluster))
            {
                try
                {
                    var change = _changes.Build(action, cluster);
                    planned.Summary = change.Summary;
                    planned.Manifest = change.Manifest;
                }
                catch (Exception exception) when (exception is FormatException or ArgumentException)
                {
                    planned.Summary = $"{action.Type} {action.Target}".Trim();
                }
            }
            else
            {
                planned.Summary = $"{action.Type} {action.Target}".Trim();
            }

            response.Actions.Add(planned);
        }

        response.Allowed = response.Actions.Count > 0 && response.Actions.All(a => a.Violations.Count == 0);

        _logger.LogInformation("Planned {Count} action(s) for {Instruction}; allowed: {Allowed}", response.Actions.Count, instruction, response.Allowed);
        return response;
    }

    // Enough is known to build the object even though a limit refuses it (e.g. 8 replicas), so it can be shown.
    private static bool CanDescribe(ClusterAction action, ClusterSnapshot cluster) => action.Type switch
    {
        ActionTypes.Scale => action.HasReplicas && cluster.FindDeployment(action.Target) is not null,
        ActionTypes.Autoscale => action.HasMinReplicas && action.HasMaxReplicas && action.HasCpuUtilization && cluster.FindDeployment(action.Target) is not null,
        ActionTypes.SetResources => cluster.FindDeployment(action.Target) is not null,
        ActionTypes.LimitNamespaceCpu => Quantities.TryParse(action.CpuLimit, out _),
        _ => false
    };

    #endregion

    #region Apply

    public async Task<ApplyResponse> ApplyAsync(IReadOnlyList<ClusterAction> actions, string appliedBy, CancellationToken cancellationToken)
    {
        if (actions.Count == 0)
        {
            throw new ArgumentException("There is nothing to apply.");
        }

        // The actions come back from the client: they are checked again against the cluster as it is now.
        var cluster = await _cluster.ReadAsync(cancellationToken);
        var verdicts = _guardrails.Check(actions, cluster);
        var refused = verdicts.SelectMany(v => v).ToList();
        if (refused.Count > 0)
        {
            throw new PolicyViolationException(string.Join(" ", refused));
        }

        var changes = actions.Select(action => _changes.Build(action, cluster)).ToList();

        // All or nothing, as far as the API server can tell: a change it would refuse stops them all.
        foreach (var change in changes)
        {
            await _cluster.ApplyAsync(change, dryRun: true, cancellationToken);
        }

        var response = new ApplyResponse();
        for (var i = 0; i < changes.Count; i++)
        {
            await _cluster.ApplyAsync(changes[i], dryRun: false, cancellationToken);
            _logger.LogWarning("Cluster change by {User}: {Summary}", appliedBy, changes[i].Summary);
            response.Results.Add(new AppliedAction { Action = actions[i], Summary = changes[i].Summary });
        }

        return response;
    }

    #endregion
}
