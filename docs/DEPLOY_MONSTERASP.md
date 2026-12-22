# Deploying to MonsterASP (IIS) — no Docker, no AWS

Same hosting model as CarMarketplace.

## One-time setup
1. In the MonsterASP panel create **two sites** (Staging, Production) with **.NET 10** and **two SQL Server databases**.
2. Note each database's connection string.
3. Locally: `./scripts/dev.ps1 publish` once to confirm the build.

## Server configuration (per environment)
Create `appsettings.Production.Local.json` / `appsettings.Staging.Local.json` from the matching `.example` file and
upload it next to `CardLoyalty.Api.dll`. It must contain:
* `ConnectionStrings:Database`
* `Jwt:Secret` and `Qr:Secret` — two **different** random strings, 48+ characters (`./scripts/new-secrets.ps1`)
* `Seed:Admin` (email, password, phone) — creates your admin account on first start
* `Cors:AllowedOrigins` — your admin panel URL
* `OtpDelivery` — `WhatsApp` (Meta Cloud API, approved authentication template) or `HttpSms` (any HTTP gateway).
  With `Log`, nobody outside Development can sign in.
* `Firebase:ServiceAccountPath` — the Firebase service-account key, uploaded outside `wwwroot` (leave empty for no push)

Set the environment: publish profile / web.config `ASPNETCORE_ENVIRONMENT` = `Production` or `Staging`.

## Publish
* `./scripts/deploy.ps1 -Environment Staging -Url https://staging-api.yourdomain.com` — runs the tests, publishes
  with the WebDeploy profile in `src/CardLoyalty.Api/Properties/PublishProfiles/Staging.pubxml` (download it from
  the MonsterASP panel), then checks `/health`. **Or**
* Visual Studio → Publish → import the MonsterASP WebDeploy profile, **or**
* `dotnet publish src/CardLoyalty.Api -c Release -o publish/api` and upload the folder via FTP.

On start the API applies migrations and seeds reference data (set `Database:MigrateOnStartup=false` if you prefer
to run migrations manually with `dotnet ef database update`).

## Verify
* `GET https://api.yourdomain.com/health` → `Healthy`
* `POST /api/auth/admin/login` with the seeded admin.
* Swagger is enabled on Staging only.

## Operations
* Logs: `App_Data/logs/api-YYYYMMDD.log` (14 days kept).
* Uploads: `App_Data/uploads` — include in backups together with the database.
* Rotate `Jwt:Secret` → all users must sign in again. Rotate `Qr:Secret` → only QR codes on screen at that moment fail.
