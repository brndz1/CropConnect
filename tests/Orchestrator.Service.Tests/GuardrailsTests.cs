using Orchestrator.Service.Domain;
using Orchestrator.Service.Protos;

namespace Orchestrator.Service.Tests;

public class GuardrailsTests
{
    private readonly Guardrails _guardrails = new(TestCluster.Limits());
    private readonly ClusterSnapshot _cluster = TestCluster.Snapshot();

    private List<string> Check(ClusterAction action) => _guardrails.Check(action, _cluster).ToList();

    [Fact]
    public void Scaling_within_the_limits_is_allowed() =>
        Assert.Empty(Check(TestCluster.Scale("farms-service", 4)));

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Scaling_outside_the_replica_limits_is_refused(int replicas) =>
        Assert.Single(Check(TestCluster.Scale("farms-service", replicas)));

    [Fact]
    public void Scaling_an_autoscaled_deployment_is_refused() =>
        Assert.Contains(Check(TestCluster.Scale("orders-service", 2)), v => v.Contains("autoscaled"));

    [Fact]
    public void A_protected_deployment_is_never_changed() =>
        Assert.Contains(Check(TestCluster.Scale("orchestrator-service", 2)), v => v.Contains("protected"));

    [Fact]
    public void An_unknown_deployment_is_refused() =>
        Assert.Contains(Check(TestCluster.Scale("payments-service", 2)), v => v.Contains("no Deployment"));

    [Fact]
    public void An_unknown_action_is_refused() =>
        Assert.Contains(Check(new ClusterAction { Type = "delete_namespace", Target = "" }), v => v.Contains("not a change"));

    [Fact]
    public void Resources_within_the_limits_are_allowed() =>
        Assert.Empty(Check(new ClusterAction { Type = ActionTypes.SetResources, Target = "farms-service", CpuLimit = "750m", MemoryLimit = "512Mi" }));

    [Fact]
    public void A_cpu_limit_above_the_maximum_is_refused() =>
        Assert.Contains(Check(new ClusterAction { Type = ActionTypes.SetResources, Target = "farms-service", CpuLimit = "2" }), v => v.Contains("above the maximum"));

    [Fact]
    public void A_memory_limit_too_small_to_start_is_refused() =>
        Assert.Contains(Check(new ClusterAction { Type = ActionTypes.SetResources, Target = "farms-service", MemoryLimit = "64Mi", MemoryRequest = "32Mi" }), v => v.Contains("start"));

    [Fact]
    public void A_request_above_the_current_limit_is_refused() =>
        Assert.Contains(Check(new ClusterAction { Type = ActionTypes.SetResources, Target = "farms-service", CpuRequest = "800m" }), v => v.Contains("CPU request can't be above"));

    [Fact]
    public void A_value_that_is_not_a_quantity_is_refused() =>
        Assert.Contains(Check(new ClusterAction { Type = ActionTypes.SetResources, Target = "farms-service", CpuLimit = "lots" }), v => v.Contains("not a valid"));

    [Fact]
    public void Autoscaling_within_the_limits_is_allowed() =>
        Assert.Empty(Check(new ClusterAction { Type = ActionTypes.Autoscale, Target = "farms-service", MinReplicas = 1, MaxReplicas = 4, CpuUtilization = 70 }));

    [Fact]
    public void Autoscaling_with_the_minimum_above_the_maximum_is_refused() =>
        Assert.Contains(Check(new ClusterAction { Type = ActionTypes.Autoscale, Target = "farms-service", MinReplicas = 4, MaxReplicas = 2, CpuUtilization = 70 }), v => v.Contains("minimum"));

    [Fact]
    public void Autoscaling_at_a_cpu_target_outside_the_range_is_refused() =>
        Assert.Contains(Check(new ClusterAction { Type = ActionTypes.Autoscale, Target = "farms-service", MinReplicas = 1, MaxReplicas = 3, CpuUtilization = 99 }), v => v.Contains("CPU target"));

    [Fact]
    public void Disabling_autoscaling_needs_an_autoscaler()
    {
        Assert.Empty(Check(new ClusterAction { Type = ActionTypes.DisableAutoscaling, Target = "orders-service" }));
        Assert.Single(Check(new ClusterAction { Type = ActionTypes.DisableAutoscaling, Target = "farms-service" }));
    }

    [Fact]
    public void A_namespace_cpu_limit_every_pod_fits_in_is_allowed() =>
        Assert.Empty(Check(new ClusterAction { Type = ActionTypes.LimitNamespaceCpu, CpuLimit = "500m", CpuRequest = "50m" }));

    [Fact]
    public void A_namespace_cpu_limit_below_a_current_limit_is_refused()
    {
        var violations = Check(new ClusterAction { Type = ActionTypes.LimitNamespaceCpu, CpuLimit = "250m" });

        Assert.Contains(violations, v => v.StartsWith("api-gateway has a CPU limit of 500m"));
        Assert.Contains(violations, v => v.StartsWith("orders-service"));
    }

    [Fact]
    public void Restricting_the_entry_point_is_refused() =>
        Assert.Contains(Check(new ClusterAction { Type = ActionTypes.RestrictIngress, Target = "web", AllowFrom = { "api-gateway" } }), v => v.Contains("entry point"));

    [Fact]
    public void Restricting_ingress_needs_known_sources()
    {
        Assert.Empty(Check(new ClusterAction { Type = ActionTypes.RestrictIngress, Target = "farms-service", AllowFrom = { "api-gateway", "orders-service" } }));
        Assert.Contains(Check(new ClusterAction { Type = ActionTypes.RestrictIngress, Target = "farms-service" }), v => v.Contains("at least one"));
        Assert.Contains(Check(new ClusterAction { Type = ActionTypes.RestrictIngress, Target = "farms-service", AllowFrom = { "internet" } }), v => v.Contains("'internet'"));
    }

    [Fact]
    public void Too_many_actions_in_one_instruction_are_refused()
    {
        var actions = Enumerable.Range(0, 6).Select(_ => new ClusterAction { Type = ActionTypes.Restart, Target = "farms-service" }).ToList();

        var verdicts = _guardrails.Check(actions, _cluster);

        Assert.All(verdicts.Take(5), Assert.Empty);
        Assert.Contains(verdicts[5], v => v.Contains("At most 5"));
    }
}

public class GuardrailSequenceTests
{
    [Fact]
    public void Scaling_after_disabling_autoscaling_in_the_same_plan_is_allowed()
    {
        var guardrails = new Guardrails(TestCluster.Limits());
        ClusterAction[] actions = [new() { Type = ActionTypes.DisableAutoscaling, Target = "orders-service" }, TestCluster.Scale("orders-service", 4)];

        Assert.All(guardrails.Check(actions, TestCluster.Snapshot()), Assert.Empty);
    }

    [Fact]
    public void A_refused_action_does_not_count_for_the_next_ones()
    {
        var guardrails = new Guardrails(TestCluster.Limits());
        ClusterAction[] actions = [new() { Type = ActionTypes.DisableAutoscaling, Target = "farms-service" }, TestCluster.Scale("farms-service", 9)];

        var verdicts = guardrails.Check(actions, TestCluster.Snapshot());

        Assert.NotEmpty(verdicts[0]);
        Assert.NotEmpty(verdicts[1]);
    }

    [Fact]
    public void The_strict_cpu_limit_is_the_largest_one_in_use() =>
        Assert.Equal("500m", Orchestrator.Service.Language.Prompts.StrictCpuLimit(TestCluster.Snapshot()));
}
