using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Orchestrator.Service.Domain;
using Orchestrator.Service.Protos;

namespace Orchestrator.Service.Language;

public sealed record Interpretation(string Text, IReadOnlyList<ClusterAction> Actions);

public interface IInstructionInterpreter
{
    string Model { get; }

    Task<Interpretation> InterpretAsync(string instruction, ClusterSnapshot cluster, CancellationToken cancellationToken);
}

public sealed class LanguageModelUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class UnreadableAnswerException(string message, Exception? inner = null) : Exception(message, inner);

// Asks a local model (Ollama) to turn the instruction into actions. The answer is constrained to a JSON schema whose
// targets are the real Deployments, so the model can only pick from what exists; the guardrails check the rest.
public sealed class OllamaInterpreter : IInstructionInterpreter
{
    private readonly HttpClient _http;
    private readonly OrchestratorOptions _options;
    private readonly ILogger<OllamaInterpreter> _logger;

    public OllamaInterpreter(HttpClient http, IOptions<OrchestratorOptions> options, ILogger<OllamaInterpreter> logger)
    {
        _http = http;
        _options = options.Value;
        _logger = logger;
    }

    public string Model => _options.Ollama.Model;

    public async Task<Interpretation> InterpretAsync(string instruction, ClusterSnapshot cluster, CancellationToken cancellationToken)
    {
        var request = new JsonObject
        {
            ["model"] = _options.Ollama.Model,
            ["stream"] = false,
            ["format"] = Schema(cluster),
            // The answer is a short JSON object: a cap keeps a confused model from running for minutes.
            ["options"] = new JsonObject { ["temperature"] = 0, ["num_predict"] = 400 },
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = Prompts.System(cluster, _options) },
                new JsonObject { ["role"] = "user", ["content"] = instruction }
            }
        };

        if (_options.Ollama.NumThread is { } threads)
        {
            request["options"]!["num_thread"] = threads;
        }

        if (_options.Ollama.DisableThinking)
        {
            request["think"] = false;
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.PostAsJsonAsync("api/chat", request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new LanguageModelUnavailableException($"The language model at {_options.Ollama.Url} is not reachable.", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LanguageModelUnavailableException($"The language model took longer than {_options.Ollama.Timeout.TotalSeconds:0} s to answer.", exception);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogWarning("Ollama answered {StatusCode}: {Body}", (int)response.StatusCode, body);
                throw new LanguageModelUnavailableException($"The language model answered {(int)response.StatusCode} (is the model {_options.Ollama.Model} pulled?).");
            }

            var chat = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var content = chat?["message"]?["content"]?.GetValue<string>() ?? string.Empty;
            _logger.LogInformation("Model {Model} answered {Answer}", _options.Ollama.Model, content);

            return Parse(content);
        }
    }

    #region Answer

    internal static Interpretation Parse(string content)
    {
        JsonObject answer;
        try
        {
            answer = JsonNode.Parse(content) as JsonObject ?? throw new UnreadableAnswerException("The model's answer is not a JSON object.");
        }
        catch (JsonException exception)
        {
            throw new UnreadableAnswerException("The model's answer is not valid JSON.", exception);
        }

        var text = answer["interpretation"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var actions = new List<ClusterAction>();

        foreach (var node in answer["actions"] as JsonArray ?? [])
        {
            if (node is JsonObject item)
            {
                actions.Add(Normalize(ToAction(item)));
            }
        }

        // Small models sometimes repeat an action; the same change twice is one change.
        return new Interpretation(text, actions.Distinct().ToList());
    }

    private static ClusterAction ToAction(JsonObject item)
    {
        var action = new ClusterAction
        {
            Type = String(item, "type").ToLowerInvariant(),
            Target = String(item, "target"),
            CpuRequest = String(item, "cpu_request"),
            CpuLimit = String(item, "cpu_limit"),
            MemoryRequest = String(item, "memory_request"),
            MemoryLimit = String(item, "memory_limit")
        };

        if (Int(item, "replicas") is { } replicas) action.Replicas = replicas;
        if (Int(item, "min_replicas") is { } min) action.MinReplicas = min;
        if (Int(item, "max_replicas") is { } max) action.MaxReplicas = max;
        if (Int(item, "cpu_utilization") is { } cpu) action.CpuUtilization = cpu;

        if (item["allow_from"] is JsonArray sources)
        {
            action.AllowFrom.AddRange(sources.Select(s => s?.ToString().Trim() ?? "").Where(s => s.Length > 0).Distinct());
        }

        return action;
    }

    // Keeps only the fields the action type uses: small models fill every field of the schema, often with zeros.
    internal static ClusterAction Normalize(ClusterAction action)
    {
        var clean = new ClusterAction { Type = action.Type, Target = action.Target };

        switch (action.Type)
        {
            case ActionTypes.Scale:
                if (action.HasReplicas) clean.Replicas = action.Replicas;
                break;
            case ActionTypes.SetResources:
                clean.CpuRequest = action.CpuRequest;
                clean.CpuLimit = action.CpuLimit;
                clean.MemoryRequest = action.MemoryRequest;
                clean.MemoryLimit = action.MemoryLimit;
                break;
            case ActionTypes.Autoscale:
                if (action.HasMinReplicas) clean.MinReplicas = action.MinReplicas;
                if (action.HasMaxReplicas) clean.MaxReplicas = action.MaxReplicas;
                if (action.HasCpuUtilization && action.CpuUtilization > 0) clean.CpuUtilization = action.CpuUtilization;
                break;
            case ActionTypes.LimitNamespaceCpu:
                clean.Target = string.Empty;
                clean.CpuRequest = action.CpuRequest;
                clean.CpuLimit = action.CpuLimit;
                break;
            case ActionTypes.RestrictIngress:
                clean.AllowFrom.AddRange(action.AllowFrom);
                break;
        }

        return clean;
    }

    private static string String(JsonObject item, string name) => item[name] switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text.Trim(),
        JsonValue value => value.ToString().Trim(),
        _ => string.Empty
    };

    private static int? Int(JsonObject item, string name) => item[name] switch
    {
        JsonValue value when value.TryGetValue<int>(out var number) => number,
        JsonValue value when value.TryGetValue<double>(out var number) => (int)Math.Round(number),
        JsonValue value when value.TryGetValue<string>(out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
        _ => null
    };

    #endregion

    #region Schema

    internal static JsonObject Schema(ClusterSnapshot cluster)
    {
        var deployments = new JsonArray { JsonValue.Create("") };
        foreach (var deployment in cluster.Deployments)
        {
            deployments.Add(JsonValue.Create(deployment.Name));
        }

        var components = new JsonArray();
        foreach (var workload in cluster.Workloads)
        {
            components.Add(JsonValue.Create(workload.Name));
        }

        var types = new JsonArray();
        foreach (var type in ActionTypes.All)
        {
            types.Add(JsonValue.Create(type));
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["interpretation"] = new JsonObject { ["type"] = "string" },
                ["actions"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["type"] = new JsonObject { ["type"] = "string", ["enum"] = types },
                            ["target"] = new JsonObject { ["type"] = "string", ["enum"] = deployments },
                            ["replicas"] = new JsonObject { ["type"] = "integer" },
                            ["min_replicas"] = new JsonObject { ["type"] = "integer" },
                            ["max_replicas"] = new JsonObject { ["type"] = "integer" },
                            ["cpu_utilization"] = new JsonObject { ["type"] = "integer" },
                            ["cpu_request"] = new JsonObject { ["type"] = "string" },
                            ["cpu_limit"] = new JsonObject { ["type"] = "string" },
                            ["memory_request"] = new JsonObject { ["type"] = "string" },
                            ["memory_limit"] = new JsonObject { ["type"] = "string" },
                            ["allow_from"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string", ["enum"] = components } }
                        },
                        ["required"] = new JsonArray { "type", "target" }
                    }
                }
            },
            ["required"] = new JsonArray { "interpretation", "actions" }
        };
    }

    #endregion
}

internal static class Prompts
{
    public static string System(ClusterSnapshot cluster, OrchestratorOptions options)
    {
        var text = new StringBuilder();
        var strictCpu = StrictCpuLimit(cluster);

        text.AppendLine($"""
            You translate an administrator's instruction about the CropConnect platform into changes to its Kubernetes
            namespace "{cluster.Namespace}". You only describe the changes; another system checks them against the
            platform's limits and applies them.

            Answer with JSON: "interpretation" (one short sentence in European Portuguese, whatever the language of
            the instruction, saying what will change) and "actions" (a list, possibly empty).

            Action types and their fields:
            - scale: target, replicas. "Scale X to 4 replicas", "run 2 copies of X".
            - set_resources: target, and any of cpu_request, cpu_limit, memory_request, memory_limit.
            - autoscale: target, min_replicas, max_replicas, cpu_utilization (percent of the CPU request, usually 70).
            - disable_autoscaling: target. When the target is autoscaled (see below) and the instruction asks for a fixed
              number of replicas, add disable_autoscaling for it first, then scale.
            - limit_namespace_cpu: target "", cpu_limit (maximum and default CPU limit of every container),
              optionally cpu_request (default request). "Enforce strict CPU limits in the namespace": unless a value is
              given, use cpu_limit "{strictCpu}" (the largest limit a container has now) and cpu_request "50m".
            - restrict_ingress: target, allow_from (the components that may still connect; everything else is blocked).
            - restart: target. A rolling restart.

            Rules:
            - Use only the Deployment names listed below as target; map words like "orders" or "encomendas" to them.
            - CPU in Kubernetes notation: "500m" is half a core, "1" is one core. Memory: "256Mi", "1Gi".
            - Propose exactly the values the instruction asks for, even if they look too large or too small: the
              platform checks its limits and explains any refusal. Never drop or change an action because of a limit.
            - Only add actions the instruction asks for. If it asks for something none of the types can do, or is not
              about the cluster, return no actions and say so in "interpretation".

            Deployments (name: what it does; current state):
            """);

        foreach (var deployment in cluster.Deployments)
        {
            var description = options.Descriptions.GetValueOrDefault(deployment.Name, "");
            var c = deployment.MainContainer;
            var autoscaling = deployment.Autoscaling is { } hpa ? $", autoscaled {hpa.MinReplicas}-{hpa.MaxReplicas}" : "";
            text.AppendLine($"- {deployment.Name}: {description}; {deployment.DesiredReplicas} replica(s){autoscaling}, " +
                            $"CPU {c.CpuRequest ?? "-"}/{c.CpuLimit ?? "-"}, memory {c.MemoryRequest ?? "-"}/{c.MemoryLimit ?? "-"} (request/limit)");
        }

        var others = cluster.Workloads.Select(w => w.Name).Except(cluster.Deployments.Select(d => d.Name)).ToList();
        if (others.Count > 0)
        {
            text.AppendLine($"Other components (only valid in allow_from): {string.Join(", ", others)}.");
        }

        return text.ToString();
    }

    // The smallest namespace-wide CPU limit that still admits every container as it is now.
    internal static string StrictCpuLimit(ClusterSnapshot cluster)
    {
        var limits = cluster.Workloads
            .SelectMany(w => w.Containers)
            .Select(c => c.CpuLimit)
            .Where(l => Quantities.TryParse(l, out _))
            .OrderByDescending(l => Quantities.Parse(l!))
            .ToList();

        return limits.FirstOrDefault() ?? "500m";
    }
}
