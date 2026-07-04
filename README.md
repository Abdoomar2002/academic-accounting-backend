# Academy API — .NET 8 + SQL Server (Vertical Slice Architecture)

Backend for the Academy Accounting System. Organised by **business domain / use-case** (vertical
slices), not technical layers. Each slice is a self-contained feature file containing its
request + response + handler + endpoint.

## Stack
- ASP.NET Core 8 **Minimal APIs** (pinned via `global.json`)
- **EF Core 8** code-first → **SQL Server** (LocalDB for dev)
- **JWT** bearer auth with role gating (Admin/Ceo/Manager/Marketing/Cs)
- Swagger UI for exploration
- Endpoints auto-registered by reflection (`IEndpoint`)

## Layout
```
src/AcademyApi/
  Program.cs                     # bootstrap: EF + JWT + CORS + Swagger; migrate + seed on startup
  Common/                        # IEndpoint, AuthPolicies (RequireAdmin/Manager/...), CurrentUser
  Domain/                        # shared kernel: entities + enums
  Infrastructure/
    Persistence/                 # AcademyDbContext, DbSeeder, DesignTimeDbContextFactory, Migrations/
    Auth/                        # PasswordHasher (PBKDF2), JwtTokenService
  Features/                      # ← vertical slices
    Auth/Login.cs
    Catalog/{Courses,Groups,TransferMethods}.cs
    Trainees/{RegisterTrainee,ListTrainees,TraineeLifecycle}.cs
    Installments/Installments.cs
    Expenses/Expenses.cs
    Financials/DailyClosing.cs   # ← reconciliation (system vs actual, mismatch flag)
    Marketing/VerifyLeads.cs     # lead cross-reference
```

## Run
```bash
cd backend
dotnet run --project src/AcademyApi --urls http://localhost:5080
```
On startup it applies migrations to LocalDB (`(localdb)\MSSQLLocalDB`, DB `AcademyDb`) and seeds
demo data. Open **http://localhost:5080/swagger**. Seed admin: **admin / admin123**.

Migrations: `dotnet ef migrations add <Name> --project src/AcademyApi` then `dotnet ef database update`.

## Business rules implemented
- **Financial reconciliation** — `GET /api/financials/daily-closing?date=` aggregates the day's
  incoming (bookings + installments) − outgoing (expenses) **per payment method**, compares the
  computed `systemBalance` to the manually-entered `actualBalance`, and returns `status`
  (matched/surplus/deficit/pending) per method plus `balanced` / `hasMismatch`.
  `PUT /api/financials/daily-closing/actual` upserts an actual balance.
- **Trainee lifecycle state machine** — `POST /api/trainees/{id}/postpone` (Active→Postponed,
  frees the group seat, keeps payments), `/reassign` (Postponed→Active), `/withdraw`
  (→Withdrawn, records refund). Illegal transitions return 400.
- **Registration & installment rule** — `POST /api/trainees`: when `paidAmount < totalPrice`,
  `installmentDueDate` is **required** (400 otherwise) and PayType becomes Installment.
- **Lead verification** — `POST /api/marketing/verify-leads` cross-references phone numbers
  against registered trainees → matched/missed + conversion rate.

## Key endpoints
| Method | Route | Access |
|---|---|---|
| POST | /api/auth/login | anon |
| GET/POST/DELETE | /api/courses, /api/groups, /api/transfer-methods | user/manager/admin |
| POST/GET | /api/trainees, /api/trainees/{id} | user |
| POST | /api/trainees/{id}/{postpone\|reassign\|withdraw} | manager |
| POST/GET | /api/installments | user/manager |
| POST/GET/DELETE | /api/expenses | manager/admin |
| GET/PUT | /api/financials/daily-closing[/actual] | admin |
| POST | /api/marketing/verify-leads | marketing/admin |

## Tests
Integration tests live in `tests/AcademyApi.Tests` (xUnit + `WebApplicationFactory` over an
isolated in-memory database — real HTTP, JWT and authorization pipeline). **70 tests**, all green.

```bash
cd backend
dotnet test            # stop the running API first (its DLL is file-locked)
```

Coverage: login for **all 5 roles** + failures; a full **RBAC matrix** (every protected endpoint ×
every role → 2xx/403, plus 401 when unauthenticated); reconciliation (deficit/surplus/matched/
pending + totals); the trainee **state machine** (register full/installment, partial-without-due-date
rejected, postpone/reassign/withdraw incl. illegal transitions); installment balance updates;
catalog create/duplicate; lead verification; expenses. Seeded test users: `admin/admin123`,
`ceo/ceo123`, `manager/manager123`, `marketing/marketing123`, `cs/cs123`.

## Wiring the Angular app (next step)
The Angular RxJS domain services (`FinancialReconciliationService`, stores, etc.) currently read
from `localStorage`. To switch to this API, replace each store/service's source with `HttpClient`
calls to the routes above (e.g. `GET /api/financials/daily-closing` maps 1:1 to the Angular
`DailyClosing` shape) and attach the JWT via an interceptor. CORS already allows
`http://localhost:4200` and `:4250`.
