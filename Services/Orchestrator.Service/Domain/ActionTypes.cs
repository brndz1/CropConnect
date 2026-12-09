namespace Orchestrator.Service.Domain;

// The only changes the orchestrator knows how to make. Anything else is refused.
public static class ActionTypes
{
    public const string Scale = "scale";
    public const string SetResources = "set_resources";
    public const string Autoscale = "autoscale";
    public const string DisableAutoscaling = "disable_autoscaling";
    public const string LimitNamespaceCpu = "limit_namespace_cpu";
    public const string RestrictIngress = "restrict_ingress";
    public const string Restart = "restart";

    public static readonly IReadOnlyList<string> All =
        [Scale, SetResources, Autoscale, DisableAutoscaling, LimitNamespaceCpu, RestrictIngress, Restart];

    public static bool TargetsDeployment(string type) => type != LimitNamespaceCpu;
}
