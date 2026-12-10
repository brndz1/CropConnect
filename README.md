# CropConnect

[![CI](https://github.com/brndz1/CropConnect/actions/workflows/ci.yml/badge.svg)](https://github.com/brndz1/CropConnect/actions/workflows/ci.yml)

CropConnect - Agricultural Management &amp; Marketplace Platform

The architecture, data model, RabbitMQ events, gRPC contracts and REST API are described in [docs](docs/README.md).
The web app (React, TypeScript and shadcn/ui) is in [web](web/README.md), and the mobile app (Expo, React Native and
TypeScript) for the three profiles is in [mobile](mobile/README.md). The analytics platform (the simulated history for
the MongoDB raw zone and the Databricks notebooks of the lakehouse) is in [analytics](analytics), described in
[docs/analytics.md](docs/analytics.md).

## Running with .NET Aspire

For development, the Aspire AppHost starts every service as a project, with PostgreSQL (one database per
service), RabbitMQ, Redis, MongoDB and Mailpit in containers, and opens the Aspire dashboard with their logs, distributed
traces and metrics:

```bash
dotnet run --project CropConnect.AppHost
```

- The dashboard URL (with its login token) is printed on startup. The resource list links to the web app, the
  gateway, the RabbitMQ management UI, the Mailpit inbox and the sensor simulator (Node-RED).
- Traces follow a request from the gateway through the gRPC calls between services, their PostgreSQL
  commands and the RabbitMQ messages they publish and consume.
- The services use their `appsettings.Development.json` secrets; Aspire only supplies connection strings,
  the broker and the addresses of the other services.
- Stop Docker Compose first (`docker compose stop`): both publish the services on the same ports.

## Running with Docker

`compose.yaml` starts every service with PostgreSQL, RabbitMQ, Redis and MongoDB:

```bash
docker compose up -d --build
```

Clients use the web app, the [mobile app](mobile/README.md), or the REST API of the gateway, which translates each call
to gRPC on the owning service:

| Entry point | Address |
|---|---|
| Web app | http://localhost:3000 |
| API Gateway (REST) | http://localhost:5000/api |
| API reference (Scalar) | http://localhost:5000/scalar |
| OpenAPI document | http://localhost:5000/openapi/v1.json |

Log in with `POST /api/auth/login` and send the token as `Authorization: Bearer <token>`. The token lasts 15 minutes;
`POST /api/auth/refresh` with the refresh token from the login gets the next one. A deactivated account is refused
within 15 seconds (`JwtSettings__ActiveUserCacheDuration` on the gateway), without waiting for its token to expire.
The gateway limits the calls per user or IP and the login attempts per account, with counters in Redis
(`RateLimiting__*` settings).

Only the gateway is reachable from other machines. For debugging and the tests, the services and the infrastructure
are also published on their own ports, on `127.0.0.1` only:

| Service | gRPC endpoint (h2c) |
|---|---|
| Auth | `localhost:5298` |
| Users | `localhost:5001` |
| Farms | `localhost:5002` |
| Orders | `localhost:5003` |
| Sensors | `localhost:5004` |
| Notifications | `localhost:5005` |
| Analytics ingestor (health only, HTTP) | http://localhost:5006/health/ready |

| Infrastructure | Address |
|---|---|
| PostgreSQL | `localhost:5440` (one database per service) |
| RabbitMQ (AMQP) | `localhost:5673` |
| RabbitMQ management | http://localhost:15673 (`guest` / `guest`) |
| MongoDB (analytics raw zone) | `mongodb://mongo:mongo@localhost:27018/?authSource=admin` |
| Mailpit (notification emails) | http://localhost:8025 |
| Aspire dashboard (logs, traces, metrics) | http://localhost:18888 |

- Each service applies its migrations on startup; Auth also creates the bootstrap administrator
  (`admin@cropconnect.test`).
- The defaults are for development only. Copy `.env.example` to `.env` to change secrets, credentials
  and ports.
- Every service exports its logs, distributed traces and metrics over OTLP to the standalone Aspire
  dashboard, as under Aspire. It has no login, so Compose only publishes it on `127.0.0.1`.
- Data is kept in the `postgres-data`, `rabbitmq-data` and `mongo-data` volumes; `docker compose down -v` removes it. Redis
  only holds the gateway's rate limit counters, which matter for the current window alone, so it has no volume
  and is not published.
- Emails are caught by Mailpit: the notifications and the account emails (email verification, password reset,
  invitation, welcome, password changed, account deactivated or reactivated), whose links open the web app. To
  deliver them for real, set in `.env` `EMAIL_PROVIDER=Smtp` with `SMTP_HOST`, `SMTP_PORT`, `SMTP_USERNAME`,
  `SMTP_PASSWORD` and a verified `EMAIL_FROM_ADDRESS` (e.g. Brevo's relay). Self-registered users log in only
  after opening the link in the verification email.
- The farm sensors are simulated by Node-RED, which only starts with the `simulation` profile so the tests
  never see its random alerts: `docker compose --profile simulation up -d --build`. See
  [Simulation/node-red](Simulation/node-red/README.md).

Each service can also be built on its own from the repository root, for example:

```bash
docker build -f Services/Auth.Service/Dockerfile -t cropconnect/auth-service .
```

## Running on Kubernetes and Azure

The same images run on Kubernetes: on Minikube with a single `helm install` of the
[Helm chart](deploy/helm/cropconnect/README.md), which also brings the [cluster orchestrator](docs/orchestrator.md)
(change the cluster in plain words, through a local language model and guardrails), on Docker Desktop, or in the cloud on Azure Kubernetes Service, with
horizontal autoscaling and scripts to create, deploy, stop and start the Azure environment. See
[deploy](deploy/README.md).

## Unit tests

Each service has a unit test project in `tests/` (`Auth.Service.Tests`, `Orders.Service.Tests`, ...,
`CropConnect.ApiGateway.Tests`). They cover the domain rules, who may do what, and the application services,
which run against an in-memory SQLite database built from the real EF Core model, with fakes for the other
services, the broker and the email provider. They need nothing running:

```bash
dotnet test CropConnect.UnitTests.slnf
```

The few paths that depend on PostgreSQL itself (row locks with `FOR UPDATE`, `ILIKE` search) are left to the
end-to-end tests.

## End-to-end tests

`tests/CropConnect.EndToEndTests` tests the running platform from the outside, the way clients use it: through
the gateway's REST API, RabbitMQ (as the sensors do) and Mailpit (the notification emails). Start the stack with
`compose.e2e.yaml`, which replaces Open-Meteo with a local stub so the tests do not depend on the internet, and
run them:

```bash
docker compose -f compose.yaml -f compose.e2e.yaml up -d --build --wait
dotnet test tests/CropConnect.EndToEndTests --filter "Category!=Resilience"
```

GitHub Actions (`.github/workflows/ci.yml`) builds the solution and runs the unit tests, the web and mobile checks
and `helm lint` on every push and every pull request. On pull requests, on `main` and on `v*` tags it also runs both
end-to-end suites against Docker Compose and builds the eleven images. On `main` and on `v*` tags it then publishes
them to GitHub Container Registry as `ghcr.io/brndz1/cropconnect/<image>`, tagged with the commit SHA (plus
`latest` on `main` and the tag's name on a tag), ready for the
[Helm chart](deploy/helm/cropconnect/README.md#images-from-github-container-registry).

The resilience tests stop and restart containers to check that orders and emails survive an outage of
Notifications or of the mail server, so they run on their own:

```bash
dotnet test tests/CropConnect.EndToEndTests --filter "Category=Resilience"
```

To test another environment (e.g. the Aspire AppHost), set `CROPCONNECT_GATEWAY_URL`,
`CROPCONNECT_RABBITMQ_MANAGEMENT_URL` and `CROPCONNECT_MAILPIT_URL`.

## Postman

The [Postman collection](postman/README.md) runs the same business flows through the REST API, against Docker
Compose or Azure, from Postman or with Newman.
