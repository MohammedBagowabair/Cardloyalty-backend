# Architecture

## 1. What we kept from CarMarketplace (the reference) and what we changed

| Area | CarMarketplace | CardLoyalty | Why |
|---|---|---|---|
| Layers | Domain / Application / Infrastructure / ApiService | Same 4 layers, prefixed `CardLoyalty.*`, under `src/` | Proven, familiar |
| CQRS | MediatR 14 commands → handler → *service* in Infrastructure | MediatR **12.5** (Apache-2.0); logic lives **in the handler**, one file per feature | Removes the pass-through service layer (half the files); MediatR 13+ needs a paid licence key |
| Validation | FluentValidation referenced but no validators | `ValidationBehavior` runs validators for every request | Every input is actually validated |
| Mapping | AutoMapper | Hand-written projections (`Select(new Dto(...))`) | AutoMapper 15+ is commercial; projections are faster and compile-checked |
| Response | `ApiResultModel { code, message, content, error }` | Same envelope, Arabic/English message by `Accept-Language` | Flutter/web clients parse one shape |
| Errors | `CoreException` + big `switch` | `AppException(AppError)` + `Errors` catalog with stable codes + HTTP status | One place to read every error |
| Auth | Email/password + Google + OTP email, JWT + hashed refresh | **Phone + OTP** (customers/staff), email+password (admin panel only), JWT + SHA-256 hashed rotating refresh tokens with reuse detection | Yemeni users sign in by phone |
| Authorization | Permission catalog in JWT | Platform roles in JWT (`Admin`, `Support`) + **business roles from DB per request** | Removing a cashier takes effect instantly |
| Secrets | `appsettings.Local.json` pattern | Same + `ValidateOnStart` for secret lengths | |
| Hosting | MonsterASP WebDeploy | Same | No Docker / AWS |
| Aspire | AppHost + ServiceDefaults | Not used | Single API, nothing to orchestrate |

## 2. Domain model

```
User ──< BusinessMember >── Business ──< LoyaltyProgram ──< ProgramReward (stages)
  │                            │                 │
  │                            └──< BusinessSubscription >── SubscriptionPlan
  │
  └──< LoyaltyCard (one per customer per program)
           │
           ├──< StampTransaction (immutable ledger, QR nonce)
           └──< CustomerReward (unlocked stage → Available / Redeemed / Expired / Cancelled)
```

* **Every user is a customer.** Business roles (Owner / Manager / Cashier) come from `BusinessMember`; admin-panel access from `User.PlatformRole`. One app, modes chosen from `GET /api/me` → `memberships`.
* **Program** = a stamp card: `StampsRequired` (e.g. 10) + reward ladder (e.g. 5 → cookie, 10 → coffee). The last stage must equal `StampsRequired`. When full, the card starts a new cycle automatically.
* **Ledger first.** `StampTransaction` stores before/after snapshot; the card's numbers are a cache that can be rebuilt.
* **Structure lock.** Once any customer holds a card, `StampsRequired` and thresholds cannot change (texts and limits can). Create a new program instead — customers' progress is never silently re-interpreted.

## 3. The stamping flow (the heart of the system)

```
Customer app                    API                                   Cashier app
GET /me/qr-token  ───────────►  HMAC-signed token, 90 s, random nonce
show QR  ─────────────────────────────────────────────────────────────►  scan
                                 POST scanner/scan   ◄───────────────────  preview: cards, rewards, can-stamp?
                                 POST scanner/stamps ◄───────────────────  programId, quantity
                                   1. caller is active staff of business
                                   2. business Active + subscription running
                                   3. QR signature + expiry valid, not own card
                                   4. nonce unused at this business (else idempotent replay / 409)
                                   5. quantity ≤ MaxStampsPerVisit, cooldown, daily limit
                                   6. card.AddStamps → rewards unlocked → ledger row → notifications
                                   7. one SaveChanges (atomic) + optimistic concurrency on the card
```

Anti-fraud summary:

| Threat | Control |
|---|---|
| Screenshot / shared QR | Token expires in 90 s; nonce unique per business (DB unique index) |
| Forged QR | HMAC-SHA256 with server secret |
| Cashier stamping themselves / friends repeatedly | Self-stamp blocked; per-card cooldown; per-day limit; every stamp records the cashier |
| Mistakes | Revoke latest stamp (cashier 30 min, manager 72 h), cancels rewards it unlocked if unused |
| Double tap / network retry | Same QR + same request → original result returned (`wasReplay: true`) |
| Race between two cashiers | `ConcurrencyStamp` on card & reward → 409, client retries |
| OTP brute force | 5 attempts per code, 60 s resend cooldown, 5 codes/hour/phone, IP rate limits |
| Stolen refresh token | Rotation on every refresh; reusing an old token revokes all sessions |

## 4. Cross-cutting

* **Time**: everything stored in UTC; "per day" limits use `Loyalty:UtcOffsetHours = 3` (Yemen, no DST). `TimeProvider` is injected everywhere → deterministic tests.
* **Auditing**: `AuditingInterceptor` fills `CreatedAt/By`, `UpdatedAt/By`.
* **Deletes**: all FKs are `Restrict`; nothing cascades. History is never lost.
* **Background jobs**: `MaintenanceService` (hosted, hourly) expires rewards and purges old OTPs / refresh tokens. No external scheduler.
* **Files**: logos/covers on local disk (`App_Data/uploads`), magic-byte checked, served by `GET /api/files/{id}` with long cache.
* **Observability**: Serilog → console + rolling file `App_Data/logs`, request logging, `/health` (includes DB check).
* **Security headers, CORS allow-list, response compression, output cache for catalog, rate limiting** (otp / auth / scanner / public).

## 5. Adding a feature (recipe)

1. Entity / rule in `Domain` (+ error codes in `Errors.cs`).
2. EF configuration in `Infrastructure/Persistence/Configurations.cs`, then `./scripts/dev.ps1 migration <Name>`.
3. `Application/Features/<Area>/<Feature>.cs`: record command/query + validator + handler.
4. Controller action → `Send(command)`.
5. Unit test the rule (domain) and the handler (InMemory harness in `TestSupport.cs`).
