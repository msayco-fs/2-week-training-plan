# Demo cheat sheet: multi-tenant invoice reporting

Sections follow the demo order.

## 1. Opening line (30 sec)

- "This is an ASP.NET Core (.NET 10) API. Car dealers (tenants) share one database, and each dealer gets monthly and quarterly invoice reports."
- "It's a training project about security. In Phase 1 I added an authorization bug on purpose. Then I fixed it, tested the fix, and hardened the app."
- Stack: .NET 10, EF Core, SQL Server, Hangfire, Mailjet/Mailpit, xUnit with Testcontainers, GitHub Actions CI.
- Don't spend time on the Angular frontend. It's only the standard starter.

## 2. The problem (the story hook)

- **Phase 1 bug:** the API read the tenant from the `X-Dealer-Id` header but never checked that the caller belonged to that tenant.
- **Impact:** a user from dealer-alpha changes the header to `dealer-bravo` and sees bravo's invoices. This is a cross-tenant data leak (an IDOR, or Insecure Direct Object Reference).
- Reference: [training/phase-1-vulnerability.md](training/phase-1-vulnerability.md)

## 3. The fix: tenant authorization policy

- **Key idea:** "Resolving the tenant" (does it exist?) is kept separate from "authorizing the tenant" (may this caller use it?).
  - [Tenancy/TenantResolver.cs](../backend/InvoiceReporting.Api/Tenancy/TenantResolver.cs) checks the format and looks the tenant up.
  - [Security/TenantAccessHandler.cs](../backend/InvoiceReporting.Api/Security/TenantAccessHandler.cs) decides access using only the JWT.
- **A request is allowed only when:**
  - the caller has the `PlatformAdmin` role (admin bypass), **or**
  - the caller has **exactly one** `tenant_id` claim that matches the requested tenant.
- **Everything else is denied:** no claim, two claims, the wrong tenant, `Admin` or `platformadmin` instead of `PlatformAdmin`, or an "admin" flag sent in the header or query string.
- **Nice detail to mention:** the claim pattern is checked *before* lowercasing. Lowercasing turns the Kelvin sign (K, U+212A) into `k`, so a crafted claim could otherwise match a real tenant.
- **Standard users can omit the header.** The app then uses their own `tenant_id` claim. Admins must always send the header.

## 4. Live demo: monthly report

Run `docker compose up --build` (API on port 5080), or `dotnet run --project backend/InvoiceReporting.Api --launch-profile http` (API on port 5014).

**Make the tokens first:**

```bash
dotnet user-jwts create --project backend/InvoiceReporting.Api --name alice@alpha.test --claim tenant_id=dealer-alpha --output token
dotnet user-jwts create --project backend/InvoiceReporting.Api --name admin@platform.test --role PlatformAdmin --output token
```

**Use Swagger UI at `/swagger`.** Click **Authorize** and paste the token without the "Bearer " prefix.

| Show this | Expect |
| --- | --- |
| Alice → `dealer-alpha`, `month=2026-11` | `200`, only alpha's invoices plus a total |
| Alice → `dealer-bravo` (**the Phase 1 attack**) | `403`, empty body, no report run |
| Alice, no header | `200`, uses her own claim |
| Admin → `dealer-bravo` | `200` |
| No token | `401` |
| `month=2026-13` | `400` ProblemDetails |
| Spam requests | `429` (limit: 60 per minute per caller) |

- `month=2026-11` has data because the development seed adds 20 November invoices per tenant.
- **Point to make:** an unknown tenant returns `403` for normal users, not `404`. Attackers can't use the API to find out which tenants exist.

## 5. Hardening (Phase 3)

- **STRIDE-lite threat model** and a sweep of the repo for the same bug: [day-03-threat-model.md](../day-03-threat-model.md)
- **Denial logging:** each `403` logs event **4030** with the subject, the tenant and a reason code. The raw claim value is never logged.
- **Probe alert:** 5 denials in 5 minutes from one caller logs event **4031**.
  - Limitation: the counter is per instance. With several instances, build the alert in the log platform from event 4030.
- **Rate limiting** per caller.
- **Forwarded headers** are accepted only from known proxies, so callers can't fake their IP.
- **Startup check:** outside Development, the app refuses to start without a JWT authority and audience.

## 6. Quarterly reports (the biggest feature)

- **Flow:** a Hangfire recurring job builds a CSV per tenant. Then each recipient gets a zipped CSV by email.
- **Admin trigger:** `POST /api/admin/quarterly-reports/{year}/{quarter}`
  - Returns `202` plus a `jobId` straight away, so no timeouts on big quarters.
  - Check progress with `GET /api/admin/quarterly-reports/runs/{jobId}`.
  - Two checks: the `PlatformAdmin` role **and** the tenant policy.
  - A job id from another tenant returns `404`, so job ids don't reveal other tenants' runs.
- **Demo:** open the Hangfire dashboard at `/hangfire`, trigger `quarterly-invoice-report`, then open Mailpit at `http://localhost:8025`. Each recipient gets one email.
- **Trigger it again and no new emails arrive.** Talk about idempotency:
  - A delivery row is claimed before each send.
  - If a job died halfway through, the job that takes over asks Mailjet whether the email already went out.
  - A unique index allows only one audit entry per tenant and quarter.
- **Failure handling:** emails that can't be sent are written to the audit log with a reason (`too-large`, `rejected`, `retries-exhausted:*`). The audit entry never contains the email address. Support has a runbook query in the README.

## 7. Performance and reliability

- **Capacity test:** 2.9M rows. A missing covering index caused full table scans.
  - Adding `INCLUDE (CustomerName, Amount)` cut logical reads from about 56k to 5k pages.
  - Details: [day-07-capacity-calc.md](day-07-capacity-calc.md) and [TODO-later.md](../TODO-later.md)
- **Real limit is email size, not run time.** Zipping raised it from about 214k to about 910k rows per report.
- **Streaming:** `IAsyncEnumerable` sends each row from the database straight to the CSV, so a big quarter is never held in memory.
- **Async and cancellation from end to end.** The build *fails* on blocking calls:
  - VSTHRD analyzers catch `.Result`, `.Wait()` and `async void`.
  - `Task.Run` is banned.
- **Atomic CSV writes:** each run writes its own temp file, then renames it into place.

## 8. Testing and CI

- **Integration tests run against real SQL Server 2022** through Testcontainers, not SQLite. They use the same migrations, collation and indexes as production.
- **Tenant authorization tests (A–G):**
  - Test A is the regression test for the Phase 1 bug.
  - Run them live: `dotnet test InvoiceReporting.slnx --filter "FullyQualifiedName~TenantAuthorizationTests"`
- **CI:** GitHub Actions builds and tests the backend and lints, tests and builds the frontend on every PR.

## 9. Be honest about limits (if asked)

- Tests use `TestAuthHandler`, so real JWT validation was checked by hand only.
- The probe alert counter lives in memory, per instance.
- To do: measure the largest real tenant-quarter in production, and split emails if a report goes over the zip limit.
- This is training code with no production security review.

## 10. Closing line

"Tenant isolation is checked on every request using only the token. Every denial is logged and can raise an alert. Reports are async, can be retried safely and never send duplicate emails. And everything is proven by tests against a real SQL Server."

## Before the demo

- Make sure the Swagger UI and November seed changes are in your build. Without them, `/swagger` and the `2026-11` data are missing.
- Test runs need Docker running. The first run downloads about 1.5 GB.
- Make the tokens and do one dry run beforehand.
