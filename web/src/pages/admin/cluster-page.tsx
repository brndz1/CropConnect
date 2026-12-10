import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { Bot, CheckCircle2, Loader2, ShieldAlert, ShieldCheck, Sparkles } from "lucide-react"
import { useState, type FormEvent } from "react"
import { toast } from "sonner"
import { ConfirmDialog } from "@/components/confirm-dialog"
import { FieldError } from "@/components/field-error"
import { PageHeader } from "@/components/page-header"
import { ErrorState, LoadingList } from "@/components/states"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Label } from "@/components/ui/label"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { Textarea } from "@/components/ui/textarea"
import { api, errorMessage } from "@/lib/api"
import type { AppliedChanges, ClusterPlan, ClusterState, PlannedAction } from "@/lib/types"

const EXAMPLES = [
  "Escala o serviço de sensores para 3 réplicas",
  "Garante limites estritos de CPU no namespace",
  "Põe o autoscaling das encomendas entre 2 e 4 réplicas",
  "Só o gateway e as encomendas podem falar com o serviço das quintas",
  "Escala as quintas para 20 réplicas",
]

const MAX_LENGTH = 500

function PlannedActionCard({ planned }: { planned: PlannedAction }) {
  const allowed = planned.violations.length === 0
  return (
    <li className="grid gap-3 rounded-xl border p-4">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <p className="font-medium">{planned.summary}</p>
        {allowed ? (
          <Badge variant="secondary">
            <ShieldCheck aria-hidden /> Permitido
          </Badge>
        ) : (
          <Badge variant="destructive">
            <ShieldAlert aria-hidden /> Recusado
          </Badge>
        )}
      </div>
      {!allowed && (
        <ul className="grid gap-1 text-sm text-destructive">
          {planned.violations.map((violation) => (
            <li key={violation}>{violation}</li>
          ))}
        </ul>
      )}
      {planned.manifest && (
        <details className="text-sm">
          <summary className="cursor-pointer text-muted-foreground">Manifesto Kubernetes</summary>
          <pre className="mt-2 overflow-x-auto rounded-lg bg-muted p-3 font-mono text-xs leading-5">
            {planned.manifest}
          </pre>
        </details>
      )}
    </li>
  )
}

function ClusterTable({ state }: { state: ClusterState }) {
  return (
    <section className="grid gap-3">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="text-lg font-semibold">Deployments em {state.namespace}</h2>
        <p className="text-sm text-muted-foreground">
          Limites: {state.limits.minReplicas} a {state.limits.maxReplicas} réplicas, CPU até {state.limits.maxCpuLimit},
          memória entre {state.limits.minMemoryLimit} e {state.limits.maxMemoryLimit}
        </p>
      </div>
      <div className="rounded-xl border">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>Deployment</TableHead>
              <TableHead>Réplicas</TableHead>
              <TableHead>Autoscaling</TableHead>
              <TableHead>CPU (pedido / limite)</TableHead>
              <TableHead>Memória (pedido / limite)</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {state.deployments.map((d) => (
              <TableRow key={d.name}>
                <TableCell className="font-medium">
                  {d.name} {d.protected && <Badge variant="outline">protegido</Badge>}
                </TableCell>
                <TableCell>
                  {d.readyReplicas}/{d.desiredReplicas}
                </TableCell>
                <TableCell>
                  {d.autoscalingMinReplicas != null ? `${d.autoscalingMinReplicas}–${d.autoscalingMaxReplicas}` : "—"}
                </TableCell>
                <TableCell>
                  {d.cpuRequest || "—"} / {d.cpuLimit || "—"}
                </TableCell>
                <TableCell>
                  {d.memoryRequest || "—"} / {d.memoryLimit || "—"}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </div>
    </section>
  )
}

// The natural-language orchestrator: the model proposes, the guardrails decide, the administrator confirms.
export function ClusterPage() {
  const queryClient = useQueryClient()
  const [instruction, setInstruction] = useState("")
  const [error, setError] = useState<string>()
  const [plan, setPlan] = useState<ClusterPlan>()

  const state = useQuery({
    queryKey: ["cluster"],
    queryFn: () => api.get<ClusterState>("/api/cluster"),
    refetchInterval: 10_000,
  })

  const interpret = useMutation({
    mutationFn: (text: string) => api.post<ClusterPlan>("/api/cluster/plans", { instruction: text }),
    onSuccess: (result) => setPlan(result),
    onError: (e) => setError(errorMessage(e)),
  })

  const apply = useMutation({
    mutationFn: (current: ClusterPlan) =>
      api.post<AppliedChanges>("/api/cluster/changes", { actions: current.actions.map((a) => a.action) }),
    onSuccess: (result) => {
      toast.success(
        result.results.length === 1 ? "Alteração aplicada." : `${result.results.length} alterações aplicadas.`,
      )
      setPlan(undefined)
      setInstruction("")
      queryClient.invalidateQueries({ queryKey: ["cluster"] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  function submit(event: FormEvent) {
    event.preventDefault()
    const text = instruction.trim()
    if (!text) return setError("Escreva o que pretende alterar no cluster.")
    setError(undefined)
    setPlan(undefined)
    interpret.mutate(text)
  }

  return (
    <>
      <PageHeader
        title="Cluster"
        description="Descreva uma alteração em linguagem natural. O modelo propõe as ações, as guardrails validam-nas e nada muda sem a sua confirmação."
      />

      <form onSubmit={submit} className="grid gap-3 rounded-xl border p-4 sm:p-6" noValidate>
        <Label htmlFor="instruction">Pedido</Label>
        <Textarea
          id="instruction"
          rows={3}
          maxLength={MAX_LENGTH}
          placeholder="Ex.: Escala o serviço de encomendas para 4 réplicas"
          value={instruction}
          onChange={(e) => setInstruction(e.target.value)}
        />
        <div className="flex flex-wrap gap-2">
          {EXAMPLES.map((example) => (
            <Button key={example} type="button" variant="outline" size="sm" onClick={() => setInstruction(example)}>
              {example}
            </Button>
          ))}
        </div>
        <FieldError message={error} />
        <div className="flex flex-wrap items-center gap-3">
          <Button type="submit" disabled={interpret.isPending}>
            {interpret.isPending ? <Loader2 className="animate-spin" /> : <Sparkles />}
            Interpretar
          </Button>
          {interpret.isPending && (
            <span className="text-sm text-muted-foreground">
              O modelo está a analisar o pedido; pode demorar um minuto.
            </span>
          )}
        </div>
      </form>

      {plan && (
        <section className="mt-6 grid gap-4 rounded-xl border p-4 sm:p-6" aria-live="polite">
          <div className="flex flex-wrap items-start justify-between gap-2">
            <h2 className="flex items-center gap-2 text-lg font-semibold">
              <Bot className="size-5 text-primary" aria-hidden /> Plano
            </h2>
            <Badge variant="outline">{plan.model}</Badge>
          </div>
          <p>{plan.interpretation}</p>
          {plan.actions.length === 0 ? (
            <p className="text-sm text-muted-foreground">Nenhuma alteração ao cluster corresponde a este pedido.</p>
          ) : (
            <ul className="grid gap-3">
              {plan.actions.map((planned, i) => (
                <PlannedActionCard key={i} planned={planned} />
              ))}
            </ul>
          )}
          <div className="flex flex-wrap gap-3">
            {plan.allowed ? (
              <ConfirmDialog
                trigger={
                  <Button disabled={apply.isPending}>
                    {apply.isPending ? <Loader2 className="animate-spin" /> : <CheckCircle2 />}
                    Aplicar
                  </Button>
                }
                title="Aplicar ao cluster?"
                description="As guardrails voltam a validar as ações e o Kubernetes testa-as (dry run) antes de as aplicar."
                confirmLabel="Aplicar"
                onConfirm={() => apply.mutate(plan)}
              >
                <ul className="list-disc pl-5 text-sm">
                  {plan.actions.map((planned, i) => (
                    <li key={i}>{planned.summary}</li>
                  ))}
                </ul>
              </ConfirmDialog>
            ) : (
              plan.actions.length > 0 && (
                <p className="text-sm text-destructive">
                  As guardrails recusaram pelo menos uma ação; reformule o pedido.
                </p>
              )
            )}
            <Button variant="outline" onClick={() => setPlan(undefined)}>
              Descartar
            </Button>
          </div>
        </section>
      )}

      <div className="mt-8">
        {state.isPending ? (
          <LoadingList rows={3} />
        ) : state.isError ? (
          <ErrorState error={state.error} onRetry={() => state.refetch()} />
        ) : (
          <ClusterTable state={state.data} />
        )}
      </div>
    </>
  )
}
