# CropConnect Helm chart

The whole platform in one release: PostgreSQL, RabbitMQ and MongoDB (StatefulSets with persistent volumes), Redis,
the six services, the analytics ingestor, the gateway, the web app, the Node-RED sensor simulator, Mailpit and the
Aspire dashboard. The defaults run it on Minikube.

## Install on Minikube

```bash
minikube start --cpus 4 --memory 8g --addons metrics-server
```

Build the images and copy them into the cluster (Minikube has its own image store):

```bash
docker compose --profile simulation build
```

```bash
for image in auth-service users-service farms-service orders-service sensors-service notifications-service analytics-ingestor api-gateway web sensor-simulator; do minikube image load cropconnect/$image:latest; done
```

Then one command:

```bash
helm install cropconnect deploy/helm/cropconnect --namespace cropconnect --create-namespace --wait --timeout 10m
```

Check it, and open the web app:

```bash
helm test cropconnect --namespace cropconnect
```

```bash
minikube service web --namespace cropconnect --url
```

Change any value with `helm upgrade cropconnect deploy/helm/cropconnect --namespace cropconnect --reuse-values
--set ...`, and remove everything with `helm uninstall cropconnect --namespace cropconnect` (the volumes of the
databases stay until `kubectl delete namespace cropconnect`).

## Images from GitHub Container Registry

CI publishes every image from `main` and from `v*` tags, so the chart can install them without building anything:

```bash
helm install cropconnect deploy/helm/cropconnect --namespace cropconnect --create-namespace --wait --timeout 10m --set global.imageRegistry=ghcr.io/brndz1 --set global.imageTag=<commit SHA or tag> --set global.imagePullPolicy=Always
```

`latest` follows `main`. New packages on GitHub Container Registry are private: make them public in the
package settings, or create a pull secret and pass it in `global.imagePullSecrets`:

```bash
kubectl create secret docker-registry ghcr --namespace cropconnect --docker-server=ghcr.io --docker-username=<user> --docker-password=<token with read:packages>
```

## Values

Every value is described in [values.yaml](values.yaml). The main ones:

| Value | Default | What it does |
|---|---|---|
| `global.imageRegistry` | `""` | Prefix of the CropConnect images, for example `ghcr.io/<owner>` |
| `global.imageTag` | `latest` | Tag of the CropConnect images (a commit SHA or a release tag) |
| `global.imagePullPolicy` | `IfNotPresent` | `Always` for a moving tag in a registry |
| `global.storageClass` | `""` | Storage class of the database volumes; empty uses the cluster's default |
| `secrets.existingSecret` | `""` | Use a Secret you created instead of the development defaults |
| `config.*` | | Settings shared by every service: JWT issuer and audience, email provider, link base URL, `extraEnv` |
| `services.<name>.replicas` | `1` | Replicas, while autoscaling is off |
| `services.<name>.image` | `cropconnect/<name>` | Repository and tag of one service |
| `services.<name>.port` | `8080` | Container and Service port |
| `services.<name>.env` | | Extra environment variables of one service |
| `services.<name>.resources` | | CPU and memory requests and limits |
| `services.<name>.autoscaling` | on for the gateway, Farms, Orders and Sensors | 1 to 3 replicas at 70m of average CPU per replica |
| `web.service.type` | `NodePort` (30080) | `LoadBalancer` on a cloud cluster |
| `postgres`, `rabbitmq`, `mongodb`, `redis` | | Image, volume size and resources of the infrastructure |
| `mailpit.enabled`, `aspireDashboard.enabled`, `sensorSimulator.enabled` | `true` | The development tools and the simulator |

For example, two fixed replicas of Orders and the images of a commit from GitHub Container Registry:

```bash
helm upgrade cropconnect deploy/helm/cropconnect --namespace cropconnect --reuse-values --set global.imageRegistry=ghcr.io/<owner> --set global.imageTag=<sha> --set services.orders-service.autoscaling.enabled=false --set services.orders-service.replicas=2
```

## Secrets

The defaults are the development secrets of Docker Compose, so the chart installs with no setup. Anywhere else,
create the Secret yourself with the keys of [templates/secret.yaml](templates/secret.yaml) and install with
`--set secrets.existingSecret=<name>`, or pass the values in a file kept out of Git (`-f secrets.yaml`).

## What every service gets

- An init container that waits for the infrastructure it needs (no crash loops while PostgreSQL starts).
- Probes on `/health/ready` (readiness) and `/health/live` (liveness); the gRPC services answer only HTTP/2, so
  their probes run `curl --http2-prior-knowledge`.
- A read-only root file system, no privilege escalation, a non-root user and an in-memory `/tmp`: the services are
  stateless and every replica is interchangeable.
- A headless Service (every replica in DNS, for client-side gRPC load balancing), a ClusterIP Service for the
  gateway, or none for the analytics ingestor.
- A rollout when the shared settings or the secrets change (checksum annotations).
