# AS9100 Configuration Management — Controlled Item Register (MVP)

[![CI](https://github.com/8exgh/as9100-configuration-management/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/8exgh/as9100-configuration-management/actions/workflows/ci.yml)

Created by **8Examples Inc.**, Sean Bennett.

The identification and status-accounting spine of an AS9100 configuration-management system:
unique identification of controlled documents and parts, revision control with a formal approval
lifecycle, segregation of duties, permanent retention of superseded revisions, and a complete
audit trail — the event stream itself.

![The controlled item register — documents and parts in every lifecycle state, with the Quality
Manual's revision history open](docs/screenshots/register.png)

Built as CQRS + event sourcing in the Adam Dymitruk / Martin Dilger style: commands load the whole
aggregate stream and append events, queries project an in-memory read model on invocation, and an
in-process background processor closes the loop by polling a query and issuing a command.

## Running it

For development — postgres in Docker, API and SPA on the host with hot reload:

```bash
docker compose up -d                      # postgres:17 on :5432
dotnet run --project src/AS9100.Api       # http://localhost:5080, OpenAPI at /openapi/v1.json
cd src/web && npm install && npm run dev  # http://localhost:5173
```

Or fully dockerized — API image plus the SPA built and served by nginx (which takes over the
dev-server's proxying role, so the browser still sees one origin):

```bash
docker compose --profile full up --build  # http://localhost:8080 (override with WEB_PORT=…)
```

The SPA has a persona switcher — alice (Author), bob (Approver), carol (Reviewer), dave
(Author + Approver), erin (Admin). Switching between them is how you exercise segregation of
duties by hand: dave can normally approve, but his own revision is refused with 422.

![The approver's queue — bob sees alice's Wing Bracket submission waiting on
him](docs/screenshots/approval-queue.png)

## Testing

```bash
dotnet test    # 38 aggregate specs + 20 integration tests (needs Docker for Testcontainers)
```

The Playwright end-to-end suite runs against the real deployed stack — ephemeral postgres, the
published API container, the nginx-served SPA, and a browser driving the UI through register →
attach → submit → approve/reject → supersede → auto-obsolete, plus the segregation-of-duties
refusals (422/403) straight at the API. This is exactly what CI runs, and the e2e container's
exit code is the suite's verdict:

```bash
docker compose -f docker-compose.e2e.yml --profile test up --build --exit-code-from e2e
```

To iterate on the tests locally against that same stack:

```bash
docker compose -f docker-compose.e2e.yml up --build -d postgres api web   # web on :8080
cd tests/e2e && npm install && npx playwright install chromium
E2E_BASE_URL=http://localhost:8080 npm test
E2E_BASE_URL=http://localhost:8080 npm run screenshots   # regenerates docs/screenshots/
```

![One item's full history — revision A obsoleted on supersession, B current-approved, C in
draft with its own attachment](docs/screenshots/item-detail.png)

## Architecture

```
React SPA (Vite)
    │  bearer token, one origin via the dev-server proxy
    ▼
.NET 10 API
    ├── Commands  ─► load full aggregate stream ─► validate ─► append events ─► Postgres
    ├── Queries   ◄─ in-memory read model, incrementally projected on invocation
    └── AutoObsoleteProcessor (1s tick) ─► poll query ─► issue command
```

One append-only `events` table is the entire write model. Read models are in memory only and are
rebuilt from the stream on every start — nothing about them is persisted.

Code is organised as vertical slices: `src/AS9100.Api/Slices/<SliceName>/` holds that slice's
request shape, its pure `Decide` function and its endpoint mapping, and `src/web/src/slices/`
mirrors them on the frontend.

### Reading the code

| Where | What |
|---|---|
| `src/AS9100.Api/Domain/ControlledItemState.cs` | The aggregate and its `Evolve` fold — used by commands, the read model and the tests alike |
| `src/AS9100.Api/EventStore/PostgresEventStore.cs` | The only class that talks to Postgres |
| `src/AS9100.Api/EventStore/CommandExecutor.cs` | The load → validate → append pipeline, in one place |
| `src/AS9100.Api/ReadModel/ReadModelStore.cs` | Shared catch-up projection and the `minEventSequence` barrier |
| `src/web/src/api/client.ts` | Where the read-your-write contract lives on the frontend |

## Three things the spec did not cover

The MVP specification is followed as written, with three additions that it does not mention but
without which the design is incorrect. Each is commented at its implementation site.

**1. `bigserial` alone does not give safely pollable global ordering.**
`event_sequence` is assigned at INSERT but becomes visible at COMMIT. Two concurrent appends can
take sequences 5 and 6 while 6 commits first — a read model polling `where event_sequence > cursor`
advances past 5 and loses it permanently. Every append therefore takes a transaction-scoped
advisory lock (`PostgresEventStore.GlobalAppendLockKey`), so sequence-assignment order equals
commit order. This also makes the per-type controlled-ID counter race-free. It serialises writes,
which is the right trade at MVP scale; the scalable alternative is gap-tolerant low-watermark
polling. `EventOrderingTests` is what fails if the lock is ever removed.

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
| `403` | Role not permitted |
| `404` | Aggregate or revision missing |
| `409` | Invalid state transition, invariant violation, or optimistic-concurrency clash |
| `413` | Attachment over 10 MB |
| `422` | Segregation of duties — an author cannot approve their own revision |
| `504` | Read model did not reach the requested `minEventSequence` in time |

Order matters on approval: the role gate returns `403` before the segregation-of-duties check
returns `422`, so a caller who simply lacks the `Approver` role never sees a misleading 422.

## Authentication

`POST /auth/dev-token` mints a symmetric-key JWT with `sub` and `role` claims. It is
**development-only** — the endpoint is not mapped outside the Development environment, and the
signing key in `Auth:DevSigningKey` must be replaced before this goes anywhere real. It stands in
for a proper OAuth authority so the MVP has no external dependency; swapping in Keycloak or Entra
means changing only `DevTokenEndpoint.AddDevJwtAuthentication`.

## Inspecting the audit trail

The event stream is the audit trail — every state change, who caused it, and when:

```bash
psql postgresql://postgres:postgres@localhost:5432/as9100 \
  -c "select event_sequence, event_type, user_id, occurred_utc from events order by event_sequence;"
```

## Out of scope (per the MVP spec)

Change requests / ECR / ECN, baselines and effectivity, BOM and where-used, e-signatures, versioned
attachment storage beyond one blob per `AttachmentAttached` event, and any user/role administration
UI — roles come from token claims.
