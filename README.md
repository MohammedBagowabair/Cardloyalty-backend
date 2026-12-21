# CardLoyalty.Backend

.NET 10 Web API for the digital stamp-card loyalty platform (cafes, juice shops, fast food,
barbershops, car washes — pilot city: Mukalla). One API serves three clients:

| Client | Who | Main endpoints |
|---|---|---|
| Mobile app — customer mode | Everyone | `/api/auth/otp/*`, `/api/me/*`, `/api/catalog/*` |
| Mobile app — business mode | Owner / manager / cashier | `/api/businesses/*`, `/api/businesses/{id}/scanner/*` |
| Admin panel | Platform team | `/api/auth/admin/login`, `/api/admin/*` |

No Docker, no cloud lock-in: runs on Windows + IIS (MonsterASP, like CarMarketplace) with SQL Server.

---

## Run it locally (5 minutes)

Requirements: **.NET 10 SDK**, **SQL Server LocalDB** (comes with Visual Studio) or SQL Server Express.

```powershell
cd D:\Professional-Career\CardLoyalty.Backend
./scripts/dev.ps1 setup                    # restore, build, run tests
./scripts/dev.ps1 migration InitialCreate  # first time only — creates Persistence/Migrations
./scripts/dev.ps1 run                      # http://localhost:5080/swagger
```

On first start the API migrates the database and seeds categories, cities, plans, a dev admin and a demo cafe.

| Demo account | Login | Notes |
|---|---|---|
| Admin panel | `admin@cardloyalty.local` / `Admin@12345` | `POST /api/auth/admin/login` |
| Owner | phone `0770000001`, OTP `123456` | owns "مقهى الكورنيش" |
| Cashier | phone `0770000002`, OTP `123456` | can scan & stamp |
| Customer | phone `0770000003`, OTP `123456` | |

In Development every OTP is `123456` and is also printed in the console.
Testing from an Android phone on the same Wi-Fi: the API listens on `http://<your-PC-IP>:5080` (allow port 5080 in Windows Firewall).

### Try the full flow in Swagger
1. Customer: `otp/request` → `otp/verify` → copy `accessToken` → **Authorize** → `GET /api/me/qr-token`.
2. Cashier (new tab): sign in as `0770000002` → `POST /api/businesses/1/scanner/scan` with the QR token.
3. `POST /api/businesses/1/scanner/stamps` with `{ qrToken, programId: 1, quantity: 3 }`.
4. Customer: `GET /api/me/cards` — 3/10 stamps. Stamp again (wait 1 minute in demo) to unlock the 5-stamp reward.

---

## Solution layout

```
src/
  CardLoyalty.Domain          Entities + business rules (LoyaltyCard.AddStamps, Business status machine), error catalog
  CardLoyalty.Application     Use-cases (MediatR handlers + FluentValidation), DTOs, access rules
  CardLoyalty.Infrastructure  EF Core (SQL Server), JWT, BCrypt, QR signing, OTP, files, seeding, hourly jobs
  CardLoyalty.Api             Controllers, auth policies, rate limiting, error envelope, Swagger
tests/
  CardLoyalty.UnitTests       Domain rules, QR security, stamping/redeem/revoke handlers
docs/                         Architecture, API guide, roadmap, deployment
```

Details: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) · [docs/API.md](docs/API.md) · [docs/ROADMAP.md](docs/ROADMAP.md) · [docs/DEPLOY_MONSTERASP.md](docs/DEPLOY_MONSTERASP.md)

## Secrets

`appsettings.json` contains **no secrets**. Development values live in `appsettings.Development.json` (public, dev-only).
On a server copy `appsettings.Production.Local.json.example` → `appsettings.Production.Local.json` (git-ignored) and fill it in.
The app refuses to start without `ConnectionStrings:Database`, a 32+ char `Jwt:Secret` and a 32+ char `Qr:Secret`.

## Everyday commands

```powershell
./scripts/dev.ps1 migration <Name>   # after changing entities/configurations
./scripts/dev.ps1 db                 # apply migrations without running the API
./scripts/dev.ps1 test
./scripts/dev.ps1 publish            # ./publish/api ready for IIS / MonsterASP
```

Git flow: `master` (production) ← `develop` (integration) ← `feature/*`.
