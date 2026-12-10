# CropConnect web app

The front end of CropConnect: React 19, TypeScript, Vite, Tailwind CSS 4 and shadcn/ui (Radix), with TanStack Query
for the API calls, React Router and Recharts. It follows the visual system of the design report (section 6): Verde
Horta `#16722F` as the primary colour, Poppins for titles, buttons and numbers, Lato for body text, 48 px touch
targets, and status badges that always pair an icon with a word.

One app serves the three profiles; the JWT's role picks the navigation and the home screen (RF03):

| Profile | Screens |
|---|---|
| Visitor | Home, catalog with search and filters, product and farm details, cart, registration with email confirmation, login, password recovery |
| Client | The above, plus checkout (one order per farm), orders with their progress, cancelling, reviews, notifications, profile with password change and logout |
| Manager | Dashboard (new orders, open alerts, low stock), orders by state with the status changes, products and baskets with stock adjustment, farms and pickup schedules, reviews of the farms, sensors (current readings, history chart with the limits, alerts) |
| Administrator | Users (search, role, deactivate), farms (activate and deactivate), sensor thresholds, and the cluster: instructions in plain words to the [orchestrator](../docs/orchestrator.md), with the plan, the manifests and the guardrails' verdict before applying (Kubernetes only) |

The manager's and the administrator's screens and the charts are loaded only when needed (code splitting).

The JWT lasts 15 minutes. The app renews it with the refresh token a minute before it expires, or when a call gets a
401, and the open tabs take turns (Web Locks) so a refresh token is never used twice.

## Development

The dev server proxies `/api` to the gateway of Docker Compose (`http://localhost:5000`); set `GATEWAY_URL` to use
another one.

```bash
npm install
```

```bash
npm run dev
```

The app opens on http://localhost:5173. Other scripts: `npm run build` (type-check and production build),
`npm run lint` (oxlint), `npm run format` (Prettier, with Tailwind class sorting).

## Container

The [Dockerfile](Dockerfile) builds the app with `node:24-alpine` and serves it with `nginx:1.29-alpine`, which also
forwards `/api`, `/health/live`, `/health/ready`, `/openapi` and `/scalar` to the gateway (`GATEWAY_URL`), so the browser uses a single
origin. Docker Compose publishes it on http://localhost:3000; on Kubernetes it is the only public entry point.

## Not covered yet

What the design report lists but the API does not offer: product photos and categories, favourites,
the farm map, and sales reports. Notification and alert texts come from the backend in English.
