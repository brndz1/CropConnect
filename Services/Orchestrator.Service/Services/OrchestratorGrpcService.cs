using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Orchestrator.Service.Domain;
using Orchestrator.Service.Kubernetes;
using Orchestrator.Service.Language;
using Orchestrator.Service.Protos;

namespace Orchestrator.Service.Services;

// Only administrators may look at or change the cluster.
[Authorize]
public sealed class OrchestratorGrpcService : OrchestratorService.OrchestratorServiceBase
{
    private const string AdminRole = "Admin";

    private readonly OrchestratorEngine _engine;
    private readonly ILogger<OrchestratorGrpcService> _logger;

    public OrchestratorGrpcService(OrchestratorEngine engine, ILogger<OrchestratorGrpcService> logger)
    {
        _engine = engine;
        _logger = logger;
    }

    public override Task<ClusterStateResponse> GetClusterState(GetClusterStateRequest request, ServerCallContext context) =>
        RunAsync(context, () => _engine.GetStateAsync(context.CancellationToken));

    public override Task<PlanResponse> Plan(PlanRequest request, ServerCallContext context) =>
        RunAsync(context, () => _engine.PlanAsync(request.Instruction ?? "", context.CancellationToken));

    public override Task<ApplyResponse> Apply(ApplyRequest request, ServerCallContext context) =>
        RunAsync(context, () => _engine.ApplyAsync(request.Actions, UserId(context), context.CancellationToken));

    private async Task<T> RunAsync<T>(ServerCallContext context, Func<Task<T>> call)
    {
        RequireAdmin(context);

        try
        {
            return await call();
        }
        catch (ArgumentException exception)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, exception.Message));
        }
        catch (PolicyViolationException exception)
        {
            _logger.LogWarning("Refused by the guardrails: {Reason}", exception.Message);
            throw new RpcException(new Status(StatusCode.FailedPrecondition, exception.Message));
        }
        catch (ClusterRejectedException exception)
        {
            _logger.LogWarning(exception, "Refused by Kubernetes");
            throw new RpcException(new Status(StatusCode.FailedPrecondition, exception.Message));
        }
        catch (UnreadableAnswerException exception)
        {
            _logger.LogWarning(exception, "Unreadable answer from the model");
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The model's answer could not be understood. Try rephrasing the instruction."));
        }
        catch (LanguageModelUnavailableException exception)
        {
            _logger.LogWarning(exception, "Language model unavailable");
            throw new RpcException(new Status(StatusCode.Unavailable, exception.Message));
        }
    }

    private static void RequireAdmin(ServerCallContext context)
    {
        var user = context.GetHttpContext().User;
        var role = user.FindFirst("role")?.Value ?? user.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;

        if (!string.Equals(role, AdminRole, StringComparison.OrdinalIgnoreCase))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Only administrators can manage the cluster."));
        }
    }

    private static string UserId(ServerCallContext context) =>
        context.GetHttpContext().User.FindFirst("sub")?.Value ?? "unknown";
}
