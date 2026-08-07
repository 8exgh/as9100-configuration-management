# AS9100 Configuration Management — Controlled Item Register

[![CI](https://github.com/8exgh/as9100-configuration-management/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/8exgh/as9100-configuration-management/actions/workflows/ci.yml)

Created by **8Examples Inc.**, Sean Bennett. Live at [qms.fusenv.com](https://qms.fusenv.com).

The identification and status-accounting spine of an AS9100 configuration-management system:
unique identification of controlled documents and parts, revision control with a formal approval
lifecycle, segregation of duties, permanent retention of superseded revisions, and a complete
audit trail — the event stream itself.

Multi-tenant: an organization self-registers with its first administrator, who then creates
accounts and assigns roles (Author, Reviewer, Approver, Admin). Each organization's entire event
stream lives in its own SQLite database file; one master database holds the organizations and
accounts themselves.

![The controlled item register — documents and parts in every lifecycle state, with the Quality
Manual's revision history open](docs/screenshots/register.png)

Built as CQRS + event sourcing in the Adam Dymitruk / Martin Dilger style: commands load the whole
aggregate stream and append events, queries project an in-memory read model on invocation, and an
in-process background processor closes the loop by polling a query and issuing a command.

## Running it

For development — API and SPA on the host with hot reload, state in `./data`:

```bash
dotnet run --project src/AS9100.Api       # http://localhost:5080, OpenAPI at /openapi/v1.json
cd src/web && npm install && npm run dev  # http://localhost:5173
```

Or fully dockerized — API image plus the SPA built and served by nginx (which takes over the
dev-server's proxying role, so the browser still sees one origin):

```bash
docker compose up --build    # http://localhost:8080 (override with WEB_PORT=…)
```

Then create an organization from the sign-in page. You become its first administrator; the Users
page is where you create your team's accounts with one or more roles. Segregation of duties is
enforced regardless of roles held: someone with Author + Approver can approve others' revisions,
but their own is refused with 422.

![The approver's queue — a submission from another author waiting for
approval](docs/screenshots/approval-queue.png)

## Testing

```bash
dotnet test    # aggregate specs + integration tests against a throwaway SQLite data directory
```

The Playwright end-to-end suite runs against the real deployed stack — the published API container
in Production mode with ephemeral SQLite data, the nginx-served SPA, and a browser driving the UI
through organization sign-up → account/role administration → register → attach → submit →
approve/reject → supersede → auto-obsolete, plus tenant isolation and the segregation-of-duties
refusals (422/403) straight at the API. This is exactly what CI runs, and the e2e container's exit
code is the suite's verdict:

```bash
docker compose -f docker-compose.e2e.yml --profile test up --build --exit-code-from e2e
```

To iterate on the tests locally against that same stack:

```bash
docker compose -f docker-compose.e2e.yml up --build -d api web   # web on :8080
cd tests/e2e && npm install && npx playwright install chromium
E2E_BASE_URL=http://localhost:8080 npm test
E2E_BASE_URL=http://localhost:8080 npm run screenshots   # regenerates docs/screenshots/
```

![One item's full history — revision A obsoleted on supersession, B current-approved, C in
draft with its own attachment](docs/screenshots/item-detail.png)

## Architecture

```
React SPA (Vite)
    │  bearer token, one origin via the nginx / dev-server proxy
    ▼
.NET 10 API
    ├── /auth: organization self-registration, login          ─► master.db (SQLite)
    ├── /api/admin: accounts, roles, disable                  ─► master.db
    ├── Commands  ─► load aggregate stream ─► validate ─► append ─► tenants/<org>.db (SQLite)
    ├── Queries   ◄─ per-tenant in-memory read model, projected on invocation
    └── AutoObsoleteProcessor (1s tick) ─► poll query ─► issue command, per tenant
```

The tenant claim in the bearer token selects the organization's event database; the slices are
tenant-unaware and receive their tenant's event store, read model and command executor from DI.
One append-only `events` table per tenant is the entire write model. Read models are in memory
only and are rebuilt from the stream on every start — nothing about them is persisted.

Code is organised as vertical slices: `src/AS9100.Api/Slices/<SliceName>/` holds that slice's
request shape, its pure `Decide` function and its endpoint mapping, and `src/web/src/slices/`
mirrors them on the frontend.

### Reading the code

| Where | What |
|---|---|
| `src/AS9100.Api/Domain/ControlledItemState.cs` | The aggregate and its `Evolve` fold — used by commands, the read model and the tests alike |
| `src/AS9100.Api/EventStore/SqliteEventStore.cs` | The only class that talks to a tenant's event database |
| `src/AS9100.Api/EventStore/CommandExecutor.cs` | The load → validate → append pipeline, in one place |
| `src/AS9100.Api/Tenancy/` | The master database (organizations + accounts) and the per-tenant store cache |
| `src/AS9100.Api/Auth/` | Password hashing, JWT issuing, sign-up/sign-in and the admin endpoints |
| `src/AS9100.Api/ReadModel/ReadModelStore.cs` | Per-tenant catch-up projection and the `minEventSequence` barrier |
| `src/web/src/api/client.ts` | Where the read-your-write contract lives on the frontend |

## Three things the spec did not cover

The MVP specification is followed as written, with three additions that it does not mention but
without which the design is incorrect. Each is commented at its implementation site.

**1. Auto-assigned sequences alone do not give safely pollable global ordering.**
`event_sequence` is assigned at INSERT but becomes visible at COMMIT. Two concurrent appends can
take sequences 5 and 6 while 6 commits first — a read model polling `where event_sequence > cursor`
advances past 5 and loses it permanently. Every append therefore holds the store's append lock
for the whole transaction, so sequence-assignment order equals commit order. This also makes the
per-type controlled-ID counter race-free. It serialises writes per tenant, which is the right
trade at this scale; the scalable alternative is gap-tolerant low-watermark polling.
`EventOrderingTests` is what fails if the lock is ever removed.

**2. `minEventSequence` waits are bounded.**
The spec says a query must not return until the requested sequence is applied. Unbounded, an
unreachable sequence pins a request thread forever, so the wait gives up after ~5s and returns
`504`. The normal path never waits: the command's transaction commits before it returns.

**3. Current-approved is resolved by event order, not `ApprovedUtc`.**
The spec resolves the transient two-approved window (§8) by newest `ApprovedUtc`; a wall-clock tie
or skew would make that ambiguous. Each approval instead carries a monotonic `ApprovalOrdinal`, so
the current revision is deterministic under replay. `ApprovedUtc` is still recorded and displayed.

## Status codes

| Code | Meaning |
|---|---|
| `201` | Success — body carries `{ eventSequence }` |
| `400` | Malformed or invalid input |
| `401` | Not signed in, or credentials refused |
| `403` | Role not permitted |
| `404` | Aggregate, revision or account missing (including anything in another organization) |
| `409` | Invalid state transition, invariant violation, concurrency clash, or email already taken |
| `413` | Attachment over 10 MB |
| `422` | Segregation of duties — an author cannot approve their own revision |
| `429` | Auth rate limit — too many sign-in/sign-up attempts from one address |
| `504` | Read model did not reach the requested `minEventSequence` in time |

Order matters on approval: the role gate returns `403` before the segregation-of-duties check
returns `422`, so a caller who simply lacks the `Approver` role never sees a misleading 422.

## Authentication and tenancy

`POST /auth/register-organization` creates an organization and its first administrator, and
`POST /auth/login` signs in by email + password (PBKDF2-SHA256 hashes, per-IP rate limited).
Both return a symmetric-key JWT carrying the user, their roles, and their organization; the
tenant claim is what scopes every subsequent command and query to that organization's event
database. Administrators manage accounts at `/api/admin/users` — create, assign 1+ roles,
disable — with one invariant: the last enabled administrator can neither lose the Admin role nor
be disabled. In Production the signing key must be supplied via `Auth__SigningKey`; role changes
take effect at next sign-in (tokens live 8 hours).

## Inspecting the audit trail

The event stream is the audit trail — every state change, who caused it, and when. Each
organization's stream is one SQLite file:

```bash
sqlite3 data/tenants/<tenant-id>.db \
  "select event_sequence, event_type, user_id, occurred_utc from events order by event_sequence;"
```

## Out of scope (per the MVP spec)

Change requests / ECR / ECN, baselines and effectivity, BOM and where-used, e-signatures, and
versioned attachment storage beyond one blob per `AttachmentAttached` event.
