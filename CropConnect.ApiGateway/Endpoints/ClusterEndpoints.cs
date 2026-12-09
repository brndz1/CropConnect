using CropConnect.ApiGateway.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Orchestrator.Service.Protos;

namespace CropConnect.ApiGateway.Endpoints;

// The natural-language orchestrator of the Kubernetes cluster (Orchestrator.Service, administrators only): describe a
// change, review the plan and the manifests, then apply it.
public static class ClusterEndpoints
{
    #region Contracts

    public sealed record ClusterActionBody(
        string Type,
        string? Target,
        int? Replicas = null,
        int? MinReplicas = null,
        int? MaxReplicas = null,
        int? CpuUtilization = null,
        string? CpuRequest = null,
        string? CpuLimit = null,
        string? MemoryRequest = null,
        string? MemoryLimit = null,
        IReadOnlyList<string>? AllowFrom = null);

    public sealed record PlanBody(string Instruction);

    public sealed record ApplyBody(IReadOnlyList<ClusterActionBody> Actions);

    public sealed record DeploymentStateResponse(
        string Name,
        int DesiredReplicas,
        int ReadyReplicas,
        string CpuRequest,
        string CpuLimit,
        string MemoryRequest,
        string MemoryLimit,
        int? AutoscalingMinReplicas,
        int? AutoscalingMaxReplicas,
        bool Protected);

    public sealed record GuardrailLimitsResponse(
        int MinReplicas,
        int MaxReplicas,
        string MaxCpuLimit,
        string MaxMemoryLimit,
        string MinMemoryLimit,
        int MaxActions);

    public sealed record ClusterStateBody(string Namespace, IReadOnlyList<DeploymentStateResponse> Deployments, GuardrailLimitsResponse Limits);

    public sealed record PlannedActionResponse(ClusterActionBody Action, string Summary, string Manifest, IReadOnlyList<string> Violations);

    public sealed record PlanResponseBody(string Interpretation, IReadOnlyList<PlannedActionResponse> Actions, bool Allowed, string Model);

    public sealed record AppliedActionResponse(ClusterActionBody Action, string Summary);

    public sealed record ApplyResponseBody(IReadOnlyList<AppliedActionResponse> Results);

    #endregion

    public static IEndpointRouteBuilder MapClusterEndpoints(this IEndpointRouteBuilder routes)
    {
        var cluster = routes.MapGroup("/api/cluster").WithTags("Cluster").RequireAuthorization();

        cluster.MapGet("/", async Task<Ok<ClusterStateBody>> (OrchestratorService.OrchestratorServiceClient client, CancellationToken ct) =>
                TypedResults.Ok(ToBody(await client.GetClusterStateAsync(new GetClusterStateRequest(), cancellationToken: ct))))
            .WithSummary("The Deployments the orchestrator manages, and the guardrail limits (Admin)");

        cluster.MapPost("/plans", async Task<Ok<PlanResponseBody>> (
                    PlanBody body,
                    OrchestratorService.OrchestratorServiceClient client,
                    IOptions<DownstreamOptions> downstream,
                    CancellationToken ct) =>
                TypedResults.Ok(ToBody(await client.PlanAsync(
                    new PlanRequest { Instruction = body.Instruction ?? "" },
                    deadline: DateTime.UtcNow.Add(downstream.Value.OrchestratorTimeout),
                    cancellationToken: ct))))
            .WithSummary("Turn an instruction into a plan of changes, checked against the guardrails; changes nothing (Admin)");

        cluster.MapPost("/changes", async Task<Ok<ApplyResponseBody>> (ApplyBody body, OrchestratorService.OrchestratorServiceClient client, CancellationToken ct) =>
            {
                var request = new ApplyRequest();
                request.Actions.AddRange((body.Actions ?? []).OfType<ClusterActionBody>().Select(ToAction));
                var response = await client.ApplyAsync(request, cancellationToken: ct);
                return TypedResults.Ok(new ApplyResponseBody(response.Results.Select(r => new AppliedActionResponse(ToBody(r.Action), r.Summary)).ToList()));
            })
            .WithSummary("Apply the actions of a plan; the guardrails check them again first (Admin)");

        return routes;
    }

    #region Mapping

    private static ClusterAction ToAction(ClusterActionBody body)
    {
        var action = new ClusterAction
        {
            Type = body.Type ?? "",
            Target = body.Target ?? "",
            CpuRequest = body.CpuRequest ?? "",
            CpuLimit = body.CpuLimit ?? "",
            MemoryRequest = body.MemoryRequest ?? "",
            MemoryLimit = body.MemoryLimit ?? ""
        };

        if (body.Replicas is { } replicas) action.Replicas = replicas;
        if (body.MinReplicas is { } min) action.MinReplicas = min;
        if (body.MaxReplicas is { } max) action.MaxReplicas = max;
        if (body.CpuUtilization is { } cpu) action.CpuUtilization = cpu;
        action.AllowFrom.AddRange(body.AllowFrom ?? []);

        return action;
    }

    private static ClusterActionBody ToBody(ClusterAction action) => new(
        action.Type,
        action.Target,
        action.HasReplicas ? action.Replicas : null,
        action.HasMinReplicas ? action.MinReplicas : null,
        action.HasMaxReplicas ? action.MaxReplicas : null,
        action.HasCpuUtilization ? action.CpuUtilization : null,
        NullIfEmpty(action.CpuRequest),
        NullIfEmpty(action.CpuLimit),
        NullIfEmpty(action.MemoryRequest),
        NullIfEmpty(action.MemoryLimit),
        action.AllowFrom.Count > 0 ? action.AllowFrom.ToList() : null);

    private static ClusterStateBody ToBody(ClusterStateResponse state) => new(
        state.Namespace,
        state.Deployments.Select(d => new DeploymentStateResponse(
            d.Name, d.DesiredReplicas, d.ReadyReplicas, d.CpuRequest, d.CpuLimit, d.MemoryRequest, d.MemoryLimit,
            d.HasAutoscalingMinReplicas ? d.AutoscalingMinReplicas : null,
            d.HasAutoscalingMaxReplicas ? d.AutoscalingMaxReplicas : null,
            d.Protected)).ToList(),
        new GuardrailLimitsResponse(
            state.Limits.MinReplicas, state.Limits.MaxReplicas, state.Limits.MaxCpuLimit,
            state.Limits.MaxMemoryLimit, state.Limits.MinMemoryLimit, state.Limits.MaxActions));

    private static PlanResponseBody ToBody(PlanResponse plan) => new(
        plan.Interpretation,
        plan.Actions.Select(a => new PlannedActionResponse(ToBody(a.Action), a.Summary, a.Manifest, a.Violations.ToList())).ToList(),
        plan.Allowed,
        plan.Model);

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    #endregion
}
