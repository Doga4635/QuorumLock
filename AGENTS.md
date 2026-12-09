# Project: Concurrent Event Quota & Reservation Engine

## Overview
Full-stack mini SaaS system managing high-concurrency event ticket/quota reservations with optimistic concurrency control, role-based access control (RBAC), before/after state audit logging, and resilient webhook delivery tracking.

## Tech Stack & Architecture
- **Backend:** ASP.NET Core Web API (.NET 8+), Entity Framework Core, MS SQL Server
- **Frontend:** React + TypeScript (Vite), Tailwind CSS
- **Containerization:** Docker & Docker Compose (API, Frontend, MS SQL Server)

### Solution Layout
- `backend/src/Domain`: Entities, enums (`ReservationStatus`, `UserRole`, `WebhookDeliveryStatus`), state transition rules, domain exceptions.
- `backend/src/Application`: Use-case services, DTOs, FluentValidation validators, interfaces (`IWebhookDispatcher`, `IClock`).
- `backend/src/Infrastructure`: EF Core `AppDbContext`, MS SQL configurations, migrations, seeded users, webhook HTTP dispatcher with retry logic, background expiration worker.
- `backend/src/Api`: Thin REST Controllers, global exception handler returning RFC 7807 `ProblemDetails`, JWT auth & RBAC policies.
- `backend/tests`: Unit tests (state transitions, quota rules) and integration/concurrency tests.
- `frontend/src`: Typed API client, auth context, feature modules (`events`, `reservations`, `audit-logs`, `webhooks`).

## Core Domain Models & Rules
1. **EventPool:** `Id`, `Name`, `TotalCapacity`, `RemainingQuota`, `SalesEndsAt`, `RowVersion` (MS SQL `rowversion` concurrency token).
   - `RemainingQuota` must never drop below `0` or exceed `TotalCapacity`.
   - Reservations cannot be created after `SalesEndsAt`.
2. **Reservation:** `Id`, `EventPoolId`, `Quantity`, `Status` (`Pending`, `Confirmed`, `Cancelled`, `Expired`), `ExpiresAt`, `IdempotencyKey`, `CreatedByUserId`, `CreatedAt`.
   - Creating a reservation decrements `EventPool.RemainingQuota` immediately and sets `Status = Pending` with a short TTL (e.g., 5 minutes).
   - Duplicate requests with the same `IdempotencyKey` must return the existing reservation without decrementing quota twice.
   - Allowed transitions:
     - `Pending` -> `Confirmed` (before `ExpiresAt`)
     - `Pending` -> `Cancelled` (restores `RemainingQuota`)
     - `Pending` -> `Expired` (background worker after `ExpiresAt`, restores `RemainingQuota`)
     - `Confirmed` -> `Cancelled` (restores `RemainingQuota`)
   - Concurrent quota conflicts must return HTTP `409 Conflict` with `ProblemDetails`.
3. **User:** Seeded demo users (`Admin`, `Operator`, `Viewer`) authenticating via JWT endpoint (`POST /api/auth/login`).
   - `Viewer`: Read-only access to event pools, reservations, and audit logs.
   - `Operator`: Create, confirm, and cancel reservations.
   - `Admin`: Create/update event pools, manage webhook target config, retry failed webhooks, view all logs.
4. **AuditLog:** `Id`, `ActorUserId`, `ActorRole`, `Action`, `EntityType`, `EntityId`, `BeforeState` (JSON), `AfterState` (JSON), `OccurredAt`.
   - Every state-changing operation (quota update, reservation create/confirm/cancel/expire) must persist an `AuditLog` entry with serialized before/after snapshots.
5. **WebhookDelivery:** `Id`, `EventType`, `TargetUrl`, `Payload` (JSON), `Status` (`Pending`, `Delivered`, `Retrying`, `Failed`), `AttemptCount`, `LastStatusCode`, `LastError`, `CreatedAt`, `LastAttemptAt`.
   - Triggered on `reservation.created`, `reservation.confirmed`, `reservation.cancelled`, `reservation.expired`.
   - Implements bounded retry with backoff and records HTTP status/errors for inspection.

## Engineering Rules & Verification
- Keep Controllers thin; business logic and transactions belong in `Application` services.
- Never expose EF entities directly from API endpoints; always map to explicit Request/Response DTOs.
- All error responses must use standard `ProblemDetails` (`400`, `401`, `403`, `404`, `409`).
- Ignore `bin/`, `obj/`, and `node_modules/` when scanning files.
- Always run `dotnet build` and `dotnet test` inside `backend/` after backend changes, and `npm run build` inside `frontend/` after frontend changes before finishing a task.