using System.Text.Json.Nodes;
using Orchestrator.Service.Domain;
using Orchestrator.Service.Language;

namespace Orchestrator.Service.Tests;

public class InterpreterTests
{
    [Fact]
    public void The_answer_becomes_actions_with_only_their_own_fields()
    {
        var interpretation = OllamaInterpreter.Parse("""
            {"interpretation": "Escalar as encomendas para 4 réplicas.",
             "actions": [{"type": "scale", "target": "orders-service", "replicas": 4, "min_replicas": 0, "cpu_limit": ""},
                         {"type": "LIMIT_NAMESPACE_CPU", "target": "farms-service", "cpu_limit": "500m", "replicas": 0}]}
            """);

        Assert.Equal("Escalar as encomendas para 4 réplicas.", interpretation.Text);
        Assert.Equal(2, interpretation.Actions.Count);

        var scale = interpretation.Actions[0];
        Assert.Equal(4, scale.Replicas);
        Assert.False(scale.HasMinReplicas);

        var cpu = interpretation.Actions[1];
        Assert.Equal(ActionTypes.LimitNamespaceCpu, cpu.Type);
        Assert.Equal("", cpu.Target);
        Assert.False(cpu.HasReplicas);
    }

    [Fact]
    public void Numbers_written_as_text_are_read()
    {
        var action = Assert.Single(OllamaInterpreter.Parse("""{"interpretation": "", "actions": [{"type": "scale", "target": "web", "replicas": "3"}]}""").Actions);

        Assert.Equal(3, action.Replicas);
    }

    [Fact]
    public void A_repeated_action_counts_once()
    {
        var interpretation = OllamaInterpreter.Parse("""
            {"interpretation": "", "actions": [{"type": "limit_namespace_cpu", "target": "", "cpu_limit": "500m"},
                                               {"type": "limit_namespace_cpu", "target": "", "cpu_limit": "500m"}]}
            """);

        Assert.Single(interpretation.Actions);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    public void An_answer_that_is_not_a_json_object_is_refused(string content) =>
        Assert.Throws<UnreadableAnswerException>(() => OllamaInterpreter.Parse(content));

    [Fact]
    public void The_schema_only_offers_the_real_deployments_and_actions()
    {
        var schema = OllamaInterpreter.Schema(TestCluster.Snapshot());
        var item = schema["properties"]!["actions"]!["items"]!["properties"]!;

        var targets = item["target"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Contains("orders-service", targets);
        Assert.DoesNotContain("postgres", targets);

        var sources = item["allow_from"]!["items"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Contains("postgres", sources);

        Assert.Equal(ActionTypes.All, item["type"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()));
    }
}
