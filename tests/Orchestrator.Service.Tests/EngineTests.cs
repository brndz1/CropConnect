using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Orchestrator.Service.Domain;
using Orchestrator.Service.Language;
using Orchestrator.Service.Protos;

namespace Orchestrator.Service.Tests;

public class EngineTests
{
    private sealed class FixedInterpreter(params ClusterAction[] actions) : IInstructionInterpreter
    {
        public string Model => "test-model";

        public Task<Interpretation> InterpretAsync(string instruction, ClusterSnapshot cluster, CancellationToken cancellationToken) =>
            Task.FromResult(new Interpretation("understood", actions));
    }

    private static OrchestratorEngine Engine(FakeCluster cluster, params ClusterAction[] answer) => new(
        cluster,
        new FixedInterpreter(answer),
        new Guardrails(TestCluster.Limits()),
        new ChangeBuilder(TimeProvider.System),
        Options.Create(new OrchestratorOptions()),
        NullLogger<OrchestratorEngine>.Instance);

    [Fact]
    public async Task A_plan_shows_the_manifest_and_changes_nothing()
    {
        var cluster = new FakeCluster(TestCluster.Snapshot());

        var plan = await Engine(cluster, TestCluster.Scale("farms-service", 3)).PlanAsync("escala as quintas para 3", CancellationToken.None);

        Assert.True(plan.Allowed);
        Assert.Equal("test-model", plan.Model);
        Assert.Contains("replicas: 3", Assert.Single(plan.Actions).Manifest);
        Assert.Empty(cluster.Calls);
    }

    [Fact]
    public async Task A_plan_with_a_refused_action_is_not_allowed_but_still_shown()
    {
        var plan = await Engine(new FakeCluster(TestCluster.Snapshot()), TestCluster.Scale("farms-service", 9)).PlanAsync("escala para 9", CancellationToken.None);

        var action = Assert.Single(plan.Actions);
        Assert.False(plan.Allowed);
        Assert.NotEmpty(action.Violations);
        Assert.Contains("replicas: 9", action.Manifest);
    }

    [Fact]
    public async Task A_plan_without_actions_is_not_allowed()
    {
        var plan = await Engine(new FakeCluster(TestCluster.Snapshot())).PlanAsync("qual é a capital de França?", CancellationToken.None);

        Assert.False(plan.Allowed);
        Assert.Empty(plan.Actions);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task An_empty_instruction_is_refused(string? instruction) =>
        await Assert.ThrowsAsync<ArgumentException>(() => Engine(new FakeCluster(TestCluster.Snapshot())).PlanAsync(instruction ?? "", CancellationToken.None));

    [Fact]
    public async Task Apply_checks_the_guardrails_again_and_touches_nothing_when_they_refuse()
    {
        var cluster = new FakeCluster(TestCluster.Snapshot());

        await Assert.ThrowsAsync<PolicyViolationException>(() =>
            Engine(cluster).ApplyAsync([TestCluster.Scale("farms-service", 3), TestCluster.Scale("farms-service", 50)], "admin", CancellationToken.None));

        Assert.Empty(cluster.Calls);
    }

    [Fact]
    public async Task Apply_dry_runs_every_change_before_applying_any()
    {
        var cluster = new FakeCluster(TestCluster.Snapshot());
        ClusterAction[] actions = [TestCluster.Scale("farms-service", 3), new() { Type = ActionTypes.Restart, Target = "web" }];

        var result = await Engine(cluster).ApplyAsync(actions, "admin", CancellationToken.None);

        Assert.Equal([true, true, false, false], cluster.Calls.Select(c => c.DryRun));
        Assert.Equal(2, result.Results.Count);
    }

    [Fact]
    public async Task A_change_the_cluster_refuses_in_the_dry_run_stops_them_all()
    {
        var cluster = new FakeCluster(TestCluster.Snapshot()) { RejectSummaryContaining = "web" };
        ClusterAction[] actions = [TestCluster.Scale("farms-service", 3), new() { Type = ActionTypes.Restart, Target = "web" }];

        await Assert.ThrowsAsync<Orchestrator.Service.Kubernetes.ClusterRejectedException>(() => Engine(cluster).ApplyAsync(actions, "admin", CancellationToken.None));

        Assert.All(cluster.Calls, c => Assert.True(c.DryRun));
    }
}
