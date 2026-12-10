using System.ComponentModel.DataAnnotations;

namespace Orchestrator.Service.Domain;

// Settings of the orchestrator (section Orchestrator).
public sealed class OrchestratorOptions
{
    public const string SectionName = "Orchestrator";

    // Inside the cluster: the pod's own namespace when empty. Outside it: required, with KubeContext.
    public string Namespace { get; set; } = string.Empty;

    // Only used outside the cluster (development). Never the current context: it might be a production cluster.
    public string KubeContext { get; set; } = string.Empty;

    // The Deployments the orchestrator may change (label selector).
    [Required]
    public string ManagedSelector { get; set; } = "app.kubernetes.io/part-of=cropconnect";

    // What each component does, so the model can map "the orders service" or "encomendas" to orders-service.
    public Dictionary<string, string> Descriptions { get; set; } = [];

    [Required]
    public OllamaOptions Ollama { get; set; } = new();

    [Required]
    public GuardrailOptions Guardrails { get; set; } = new();
}

public sealed class OllamaOptions
{
    [Required]
    [Url]
    public string Url { get; set; } = "http://localhost:11434";

    [Required]
    public string Model { get; set; } = "qwen2.5:3b";

    // Thinking models (qwen3, deepseek-r1) answer faster without it, and the answer is a fixed JSON schema anyway.
    public bool DisableThinking { get; set; }

    // CPU threads for the model; empty lets Ollama choose. On a busy CPU-only node fewer threads answer faster.
    [Range(1, 64)]
    public int? NumThread { get; set; }

    // On a CPU a small model answers at a few tokens per second, so an answer can take a couple of minutes.
    [Range(typeof(TimeSpan), "00:00:05", "00:10:00")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(150);
}

// The limits no instruction can get past, whatever the model answers.
public sealed class GuardrailOptions
{
    [Range(0, 100)]
    public int MinReplicas { get; set; } = 1;

    [Range(1, 100)]
    public int MaxReplicas { get; set; } = 5;

    [Required]
    public string MaxCpuLimit { get; set; } = "1";

    [Required]
    public string MaxMemoryLimit { get; set; } = "1Gi";

    // Below this a .NET service runs out of memory before it starts.
    [Required]
    public string MinMemoryLimit { get; set; } = "128Mi";

    [Range(10, 100)]
    public int MinCpuUtilization { get; set; } = 30;

    [Range(10, 100)]
    public int MaxCpuUtilization { get; set; } = 90;

    [Range(1, 20)]
    public int MaxActions { get; set; } = 5;

    // Never changed: the orchestrator itself and the language model it depends on.
    public List<string> ProtectedDeployments { get; set; } = ["orchestrator-service", "ollama"];

    // Reached from outside the cluster, so their incoming traffic can't be restricted to other pods.
    public List<string> EntryPoints { get; set; } = ["web"];
}
