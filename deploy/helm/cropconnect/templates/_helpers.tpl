{{/* Shared template helpers. */}}

{{- define "cropconnect.chart" -}}
{{ printf "%s-%s" .Chart.Name .Chart.Version | replace "+" "_" | trunc 63 | trimSuffix "-" }}
{{- end }}

{{/*
Labels of every object. Call with (dict "root" $ "name" "<component>").
*/}}
{{- define "cropconnect.labels" -}}
helm.sh/chart: {{ include "cropconnect.chart" .root }}
app.kubernetes.io/name: {{ .name }}
app.kubernetes.io/instance: {{ .root.Release.Name }}
app.kubernetes.io/part-of: cropconnect
app.kubernetes.io/version: {{ .root.Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .root.Release.Service }}
{{- end }}

{{/*
Labels a Service or a Deployment uses to find its pods. Call with (dict "root" $ "name" "<component>").
*/}}
{{- define "cropconnect.selectorLabels" -}}
app.kubernetes.io/name: {{ .name }}
app.kubernetes.io/instance: {{ .root.Release.Name }}
{{- end }}

{{/*
A CropConnect image: global.imageRegistry (if any) / repository : tag (or global.imageTag).
Call with (dict "root" $ "image" <image values>).
*/}}
{{- define "cropconnect.image" -}}
{{- $registry := .root.Values.global.imageRegistry | default "" | trimSuffix "/" -}}
{{- $tag := .image.tag | default .root.Values.global.imageTag -}}
{{- if $registry -}}
{{ printf "%s/%s:%s" $registry .image.repository $tag }}
{{- else -}}
{{ printf "%s:%s" .image.repository $tag }}
{{- end -}}
{{- end }}

{{- define "cropconnect.secretName" -}}
{{ .Values.secrets.existingSecret | default "cropconnect-secrets" }}
{{- end }}

{{- define "cropconnect.configMapName" -}}
cropconnect-config
{{- end }}

{{/*
An environment variable read from the Secret. Call with (dict "root" $ "name" "<VAR>" "key" "<KEY>" "optional" bool).
*/}}
{{- define "cropconnect.secretEnv" -}}
- name: {{ .name }}
  valueFrom:
    secretKeyRef:
      name: {{ include "cropconnect.secretName" .root }}
      key: {{ .key }}
      {{- if .optional }}
      optional: true
      {{- end }}
{{- end }}

{{- define "cropconnect.imagePullSecrets" -}}
{{- with .Values.global.imagePullSecrets }}
imagePullSecrets:
  {{- range . }}
  - name: {{ . }}
  {{- end }}
{{- end }}
{{- end }}

{{/*
The address of a service inside the cluster, fully qualified: the services' DNS resolver ignores the search
domains. Call with (dict "root" $ "name" "<service>").
*/}}
{{- define "cropconnect.serviceUrl" -}}
{{- $service := index .root.Values.services .name -}}
http://{{ .name }}.{{ .root.Release.Namespace }}.svc.cluster.local:{{ $service.port }}
{{- end }}
