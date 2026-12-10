# Cluster orchestrator

Orchestrator.Service lets an administrator change the Kubernetes cluster by describing the change in plain words,
for example "Escala o serviço de encomendas para 4 réplicas" or "Garante limites estritos de CPU no namespace". A
local language model turns the instruction into actions. Deterministic code turns the actions into Kubernetes
objects and checks them against the guardrails. Only once the administrator confirms does the official Kubernetes
client apply them.

It runs only on Kubernetes, installed by the [Helm chart](../deploy/helm/cropconnect/README.md). In Docker Compose
and Aspire there is no cluster to manage, so `/api/cluster` answers 503.

## Flow

```mermaid
sequenceDiagram
    actor Admin
    participant Web as Web app (/admin/cluster)
    participant GW as API gateway
    participant Orch as Orchestrator.Service
    participant LLM as Ollama
    participant K8s as Kubernetes API

    Admin->>Web: "Escala as quintas para 3 réplicas"
    Web->>GW: POST /api/cluster/plans
    GW->>Orch: Plan (gRPC, JWT)
    Orch->>K8s: read Deployments, StatefulSets, HPAs
    Orch->>LLM: instruction + cluster state + JSON schema
    LLM-->>Orch: {"interpretation", "actions": [...]}
    Orch->>Orch: guardrails + Kubernetes objects (YAML)
    Orch-->>Web: plan: actions, manifests, violations
    Admin->>Web: Aplicar (confirmation)
    Web->>GW: POST /api/cluster/changes (the actions)
    GW->>Orch: Apply
    Orch->>K8s: read the cluster again, guardrails again
    Orch->>K8s: dry run of every change (dryRun=All)
    Orch->>K8s: apply every change
    Orch-->>Web: what was applied
```

The service keeps nothing between the two calls. The client sends the actions back, and they are checked again
against the cluster as it is then. A tampered request or a plan gone stale goes through the same guardrails as a new
one.

## Natural-language interface

The model gets a system prompt with:
- the action types;
- the Deployments of the namespace, each with what it does in English and Portuguese ("orders, payments and reviews
  (encomendas, pagamentos, avaliações)"), its replicas, autoscaling and resources;
- the other components.

Its answer is constrained by Ollama's structured outputs to a JSON schema. In that schema, `type` is one of the seven
action types, `target` is one of the real Deployment names and `allow_from` is one of the real component names, so
the model can't invent a name. `temperature` is 0. The answer's `interpretation` is written in European Portuguese
and shown to the administrator.

The answer is then cleaned up:
- every action keeps only the fields its type uses, since small models fill every field of the schema;
- repeated actions count once.

| Action | Fields | Kubernetes object |
|---|---|---|
| `scale` | `target`, `replicas` | Strategic merge patch of the Deployment's `spec.replicas` |
| `set_resources` | `target`, any of `cpuRequest`, `cpuLimit`, `memoryRequest`, `memoryLimit` | Patch of the main container's `resources` (matched by name) |
| `autoscale` | `target`, `minReplicas`, `maxReplicas`, `cpuUtilization` | `HorizontalPodAutoscaler` (autoscaling/v2) on CPU utilization, created or replaced |
| `disable_autoscaling` | `target` | Deletes the Deployment's `HorizontalPodAutoscaler`; the replicas stay as they are |
| `limit_namespace_cpu` | `cpuLimit`, optionally `cpuRequest` | `LimitRange` `cropconnect-cpu-limits`: maximum and default CPU limit, and default request, of every container |
| `restrict_ingress` | `target`, `allowFrom` | `NetworkPolicy` `<target>-ingress`: only the pods of the listed components may connect |
| `restart` | `target` | Patch of the pod template's `kubectl.kubernetes.io/restartedAt`, as `kubectl rollout restart` does |

The model never writes YAML. The objects are built in code (`ChangeBuilder`) and shown to the administrator as YAML
before anything is applied. Every object the orchestrator changes carries the annotation
`cropconnect.io/changed-by: orchestrator`, and every object it creates carries the label
`app.kubernetes.io/created-by: cropconnect-orchestrator`.

## Guardrails

The model only proposes; these rules decide, on Plan and again on Apply. The limits come from the chart's values
(`services.orchestrator-service.env`).

| Rule | Default |
|---|---|
| Only the release's namespace, and only the Deployments labelled `app.kubernetes.io/part-of=cropconnect` | |
| Protected Deployments are never changed | `orchestrator-service`, `ollama` |
| Replicas, and the autoscaling minimum and maximum, within limits | 1 to 5 |
| No scaling of a Deployment an HPA controls: change the autoscaling or disable it first (in the same plan, the actions are checked in order) | |
| Every container keeps a CPU and a memory limit; CPU limit at most the maximum; memory limit between the minimum and the maximum; requests above zero and not above the limits | CPU ≤ 1, memory 128Mi to 1Gi |
| Autoscaling CPU target within a range, and only for a Deployment with a CPU request | 30% to 90% |
| A namespace CPU limit must admit every container already running: none may have a larger limit, or a request above the new default limit | |
| `restrict_ingress` can't target the entry point from outside the cluster, needs at least one source, and every source must exist | entry point: `web` |
| At most a few changes per instruction | 5 |

They run before anything else, and don't depend on the model. The Kubernetes API gives a second line of defence:
- **RBAC.** The orchestrator's ServiceAccount has a Role limited to its own namespace. The Role only allows the verbs
  above on Deployments (no create or delete), HPAs, LimitRanges and NetworkPolicies, plus reading StatefulSets. The
  other services get no API token at all (`automountServiceAccountToken: false`).
- **Dry run.** Every change of a plan goes to the API server as a dry run, admission included, before any change is
  applied. A change the cluster would refuse stops the whole plan.
- **Confirmation.** The administrator sees the interpretation, every object and every violation, and has to confirm.
  A plan with a refused action can't be applied.
- **Audit.** Every applied change is logged with the administrator's user id.

## Kubernetes client

The service uses the official .NET client ([`KubernetesClient`](https://github.com/kubernetes-client/csharp)).
- **Inside the cluster** it uses the pod's ServiceAccount (`InClusterConfig`) and its namespace.
- **Outside the cluster** (development) it needs `Orchestrator:KubeContext` and `Orchestrator:Namespace` set on
  purpose. It never uses kubectl's current context, which might be a production cluster.

Readiness (`/health/ready`) checks that the Kubernetes API answers with the Role's permissions.

## Language model

Ollama runs in the cluster, with the model on its own volume, so the download only happens on the first install.

**Default model: `qwen2.5:3b`** (about 2 GB). On the test instructions it did as well as `qwen3:8b`, except that
it repeated actions, which the clean-up removes. The 1.5B and 1.7B models picked the wrong targets and actions too
often.

How long a plan takes depends on where the model runs:
- **In the cluster** it runs on the CPU. On Minikube (Docker driver, sharing the node with the rest of the platform)
  it generates about 3 tokens per second with 4 threads (`ollama.numThread`; 8 or 16 threads were slower), so a plan
  takes 30 s to 2.5 min. Every test instruction was interpreted correctly.
- **On a host with a GPU** the same model answers in 1 to 5 s. To use it, turn off `ollama.enabled` and point
  `ollama.externalUrl` at it (see the chart's README).

If the model is down or too slow, the plan fails with 503 and nothing changes.

| Setting | Meaning |
|---|---|
| `Orchestrator__Ollama__Url`, `Orchestrator__Ollama__Model`, `Orchestrator__Ollama__NumThread` | Set by the chart from `ollama.*` |
| `Orchestrator__Ollama__DisableThinking` | `true` for thinking models (qwen3, deepseek-r1) |
| `Orchestrator__Ollama__Timeout` | 150 s; the gateway waits up to `Downstream__OrchestratorTimeout` (170 s) and nginx 180 s. The default resilience handler (10 s per attempt) is removed from these two clients |

## API

| Method | Path | Description |
|---|---|---|
| GET | `/api/cluster` | The managed Deployments (replicas, autoscaling, resources, protected) and the guardrail limits |
| POST | `/api/cluster/plans` | `{"instruction": "..."}`: the interpretation, the actions with their summary, YAML and violations, and whether the plan can be applied. Changes nothing |
| POST | `/api/cluster/changes` | `{"actions": [...]}`: the plan's actions, checked again and applied |

Everything here is for administrators only: the gateway requires a token and the service requires the Admin role.
Errors follow the gateway's mapping:
- 403: not an administrator;
- 400: an empty instruction;
- 422: refused by the guardrails or by Kubernetes, or an answer from the model that can't be read;
- 503: the model or the service is unavailable.

## Code

| Path | What it does |
|---|---|
| [`Protos/orchestrator.proto`](../Services/Orchestrator.Service/Protos/orchestrator.proto) | The gRPC contract |
| [`Language/OllamaInterpreter.cs`](../Services/Orchestrator.Service/Language/OllamaInterpreter.cs) | Prompt, JSON schema, call to Ollama, clean-up of the answer |
| [`Domain/Guardrails.cs`](../Services/Orchestrator.Service/Domain/Guardrails.cs) | The policy |
| [`Domain/ChangeBuilder.cs`](../Services/Orchestrator.Service/Domain/ChangeBuilder.cs) | Actions to Kubernetes objects |
| [`Domain/OrchestratorEngine.cs`](../Services/Orchestrator.Service/Domain/OrchestratorEngine.cs) | Plan and Apply |
| [`Kubernetes/KubernetesCluster.cs`](../Services/Orchestrator.Service/Kubernetes/KubernetesCluster.cs) | Reading the namespace, dry run and apply |
| [`tests/Orchestrator.Service.Tests`](../tests/Orchestrator.Service.Tests) | Unit tests of the guardrails, the objects, the answer parsing and the flow |
