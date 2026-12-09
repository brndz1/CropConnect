# REST API

The API gateway is the only entry point for clients. It translates each REST call to gRPC on the
owning service. The full contract, with every request and response schema, is the [OpenAPI document](openapi.json);
the running gateway serves it at `/openapi/v1.json` and an interactive reference at `/scalar`.

## Authentication

1. `POST /api/auth/register` (role `Client` or `Manager`, with `firstName` and `lastName`) creates the account and its
   profile and emails a verification link. `POST /api/auth/login` returns a JWT valid for 15 minutes (`expiresIn`, in
   seconds) and a refresh token once the email is confirmed (403 before that); accounts an administrator creates are
   already confirmed. The JWT is signed with RS256 by Auth.Service, and the gateway and the services verify it with the
   public key.
2. Send it as `Authorization: Bearer <token>`. The gateway rejects a missing, invalid or expired token, and the token
   of a deactivated account within 15 seconds; the owning service then checks the role and ownership.
3. A password change or reset makes the tokens issued before it stop working; `change-password` returns a new one.
4. Before the JWT expires, `POST /api/auth/refresh` with the refresh token returns a new JWT and a new refresh token.
   Each refresh token works once (rotation): presenting a used one ends that whole session, as it means it was copied.
   A session lasts 7 days without being used. `POST /api/auth/logout` ends it, and a password change, a reset or a
   deactivation ends every session of the account.
   `resend-verification` and `forgot-password` always answer 202, so they don't reveal which emails have an account.

Roles: **Client** buys, **Manager** runs farms, **Admin** manages users, farms and thresholds. The development
administrator is `admin@cropconnect.test`.

## Conventions

- JSON in camelCase; enums as strings (`"ReadyForPickup"`); times in UTC (ISO 8601); money as decimals.
- Lists take `page` (from 1) and `pageSize` (default 20, at most 100) and return
  `{ "items": [...], "totalCount", "page", "pageSize" }`.
- Updates of farms, schedules, products, orders and thresholds carry an `expectedVersion` (it may be `null` to skip
  the check); a stale one is a 409.
- Rate limits (fixed windows, counted in Redis so every gateway replica shares them): 300 calls a minute per user, or
  per client IP without a token, and 10 login attempts per account every 15 minutes. Each response has
  `RateLimit-Limit` and `RateLimit-Remaining`; over the limit it is a 429 with `Retry-After`.
- Errors are RFC 9457 problem details (`application/problem+json`):

  ```json
  { "status": 422, "title": "Business rule violated", "detail": "Insufficient stock for product 'Batata'." }
  ```

  | Status | Meaning |
  |---|---|
  | 400 | Invalid input |
  | 401 | Missing, invalid or expired token, or deactivated account |
  | 403 | The role or ownership does not allow it |
  | 404 | Not found (also used for someone else's notification, so it is not revealed) |
  | 409 | Already exists, or modified by someone else (stale version) |
  | 422 | Business rule (insufficient stock, order not in the right status, expired basket...) |
  | 429 | Rate limit: wait the seconds in `Retry-After` |
  | 503 | A downstream service is unavailable or too slow; the detail is not exposed |

## Endpoints

The access rules each service enforces are in the [gRPC contracts](grpc.md). Token: **Public** needs none,
**Optional** works without one but shows more to the owner or an administrator (inactive farms, hidden products,
surprise basket contents), **Required** needs one.


### Auth

| Method | Path | Description | Token |
|---|---|---|---|
| POST | `/api/auth/register` | Register as a client or farm manager, with first and last name (RF01, RF02) | Public |
| POST | `/api/auth/login` | Log in and get a JWT for the other endpoints, and a refresh token (RF01) | Public |
| POST | `/api/auth/refresh` | Get a new JWT with the refresh token; the refresh token is replaced and can only be used once | Public |
| POST | `/api/auth/logout` | End the session: its refresh token stops working | Public |
| POST | `/api/auth/verify-email` | Confirm the email address with the token from the verification email | Public |
| POST | `/api/auth/resend-verification` | Send the verification email again (at most once a minute) | Public |
| POST | `/api/auth/forgot-password` | Email a link to choose a new password (valid for 1 hour) | Public |
| POST | `/api/auth/reset-password` | Choose a new password with the token from the reset or invitation email | Public |
| POST | `/api/auth/change-password` | Change your own password; returns a new token, as the old ones stop working | Required |

### Users

| Method | Path | Description | Token |
|---|---|---|---|
| GET | `/api/users` | List user accounts (administrator, RF03) | Required |
| POST | `/api/users` | Create a user account (administrator, RF03) | Required |
| GET | `/api/users/{id}` | Get a user account (own account, or any as administrator) | Required |
| PATCH | `/api/users/{id}` | Edit a user account and its role (administrator, RF03) | Required |
| PUT | `/api/users/{id}/active` | Activate or deactivate a user account (administrator, RF03) | Required |

### Profiles

| Method | Path | Description | Token |
|---|---|---|---|
| GET | `/api/users/{id}/profile` | Get a user's profile | Required |
| POST | `/api/users/{id}/profile` | Create the profile of your own user | Required |
| PUT | `/api/users/{id}/profile` | Replace the profile of your own user | Required |

### Farms

| Method | Path | Description | Token |
|---|---|---|---|
| GET | `/api/farms` | Browse the active farms (RF09); administrators can include inactive ones (RF04) | Optional |
| POST | `/api/farms` | Register a farm (manager, RF05) | Required |
| GET | `/api/farms/mine` | List the farms you manage (RF05) | Required |
| GET | `/api/farms/{id}` | Get a farm with its pickup schedules (RF09) | Optional |
| PATCH | `/api/farms/{id}` | Edit your farm (manager, RF05) | Required |
| DELETE | `/api/farms/{id}` | Delete your farm (manager, RF05) | Required |
| PUT | `/api/farms/{id}/active` | Activate or deactivate a farm (administrator, RF04) | Required |

### Pickup schedules

| Method | Path | Description | Token |
|---|---|---|---|
| GET | `/api/farms/{farmId}/pickup-schedules` | List a farm's pickup days and hours (RF09) | Public |
| POST | `/api/farms/{farmId}/pickup-schedules` | Add a pickup day and hours to your farm (manager, RF07) | Required |
| GET | `/api/pickup-schedules/{id}` | Get a pickup schedule | Public |
| PATCH | `/api/pickup-schedules/{id}` | Edit a pickup schedule (manager, RF07) | Required |
| DELETE | `/api/pickup-schedules/{id}` | Remove a pickup schedule (manager, RF07) | Required |

### Products

| Method | Path | Description | Token |
|---|---|---|---|
| GET | `/api/products` | Browse the catalog of products and baskets of every farm (RF09) | Optional |
| POST | `/api/products` | Add a product or seasonal basket to your farm (manager, RF06, RF08) | Required |
| GET | `/api/products/{id}` | Get a product or basket (RF09) | Optional |
| PATCH | `/api/products/{id}` | Edit a product or basket (manager, RF06, RF08) | Required |
| DELETE | `/api/products/{id}` | Remove a product or basket (manager) | Required |
| POST | `/api/products/{id}/stock-adjustments` | Add or remove stock (manager, RF06) | Required |

### Orders

| Method | Path | Description | Token |
|---|---|---|---|
| POST | `/api/orders` | Place an order, reserving its stock (client, RF10, RF11) | Required |
| GET | `/api/orders` | Orders received by your farms (manager, RF12) or by any farm (administrator) | Required |
| GET | `/api/orders/mine` | Your order history and status (client, RF13) | Required |
| GET | `/api/orders/{id}` | Get an order you placed or received | Required |
| PUT | `/api/orders/{id}/status` | Move an order to Confirmed or ReadyForPickup (manager, RF12) | Required |
| POST | `/api/orders/{id}/pickup` | Confirm at the farm, once paid, that you picked up the order; only the customer can (RF12) | Required |
| POST | `/api/orders/{id}/cancel` | Cancel an order and release its stock (client before ReadyForPickup, or manager, RF14) | Required |

### Reviews

| Method | Path | Description | Token |
|---|---|---|---|
| GET | `/api/farms/{farmId}/reviews` | A farm's reviews (RF15) | Public |
| POST | `/api/orders/{orderId}/review` | Review a picked-up order (client, RF15) | Required |
| GET | `/api/orders/{orderId}/review` | Get the review of an order | Required |

### Sensor thresholds

| Method | Path | Description | Token |
|---|---|---|---|
| GET | `/api/sensor-thresholds` | The global alert thresholds (administrator or manager) | Required |
| PUT | `/api/sensor-thresholds/{type}` | Change a global alert threshold (administrator, RF04) | Required |

### Sensors

| Method | Path | Description | Token |
|---|---|---|---|
| POST | `/api/alerts/{id}/acknowledge` | Mark an alert as handled (manager) | Required |
| GET | `/api/farms/{farmId}/readings` | Your farm's reading history (manager, RF18) | Required |
| GET | `/api/farms/{farmId}/readings/latest` | The latest reading of each sensor type on your farm (manager, RF18) | Required |
| GET | `/api/farms/{farmId}/alerts` | Your farm's sensor alerts (manager, RF17, RF18) | Required |

### Cluster

Only on Kubernetes (the Helm chart); see the [cluster orchestrator](orchestrator.md).

| Method | Path | Description | Token |
|---|---|---|---|
| GET | `/api/cluster` | The Deployments the orchestrator manages and the guardrail limits (administrator) | Required |
| POST | `/api/cluster/plans` | Turn an instruction in plain words into a plan of changes, checked against the guardrails; changes nothing (administrator) | Required |
| POST | `/api/cluster/changes` | Apply the actions of a plan, checked again first (administrator) | Required |

### Notifications

| Method | Path | Description | Token |
|---|---|---|---|
| GET | `/api/notifications` | Your notifications, newest first, with the unread count | Required |
| POST | `/api/notifications/{id}/read` | Mark one of your notifications as read | Required |
| POST | `/api/notifications/read-all` | Mark all your notifications as read | Required |
