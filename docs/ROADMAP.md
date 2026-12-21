# Zero → Hero roadmap

Status legend: ✅ done in this repo · 🔜 next · ⏳ later

## Phase 0 — Foundation ✅
* Clean Architecture solution (.NET 10, SQL Server, EF Core 10), same conventions as CarMarketplace.
* Secrets pattern (`*.Local.json`, startup validation), Serilog, health check, rate limiting, security headers.
* CI workflow (build + tests + "migrations up to date" check) for GitHub Actions.
* Seed: 5 categories, cities (Mukalla active), 2 plans, admin, demo cafe.

## Phase 1 — Identity ✅
* Phone + OTP login (Yemeni number normalization incl. Arabic digits), account auto-created on first login.
* JWT access (30 min) + rotating refresh (60 days) with reuse detection; logout; device tokens for push.
* Admin panel login (email + password, BCrypt), Admin/Support roles.

## Phase 2 — Core loyalty ✅
* Business registration → admin approval → free trial subscription.
* Stamp programs with multi-stage rewards, structure lock after first card.
* Staff by phone (owner adds manager/cashier; manager adds cashiers).
* Rotating signed customer QR, scan preview, stamping, redeem, revoke, manual adjust.
* Anti-fraud: cooldown, daily limit, max per visit, self-stamp block, idempotent retries, concurrency tokens.
* In-app notifications for stamps, rewards, approvals.
* Business dashboard, transactions, customers; admin dashboard, users, catalog, plans, offline payments.
* Hourly maintenance (reward expiry, OTP/token cleanup).

## Phase 3 — First run on your machine 🔜 (½ day)
1. `./scripts/dev.ps1 setup` then `./scripts/dev.ps1 migration InitialCreate` and commit the migration.
2. `./scripts/dev.ps1 run` → walk the Swagger flow in the README.
3. Create a private GitHub repo `Cardloyalty-backend`, push `master` + `develop`. CI will go green.

## Phase 4 — Connect the Flutter app 🔜 (1–2 weeks)
* `dio` client with interceptor: attach token, on `code 1003` refresh once, envelope parsing, Arabic messages.
* Secure storage for refresh token (`flutter_secure_storage`).
* Customer: QR screen (`qr_flutter`, auto-refresh 10 s before `expiresAt`), wallet, card details, rewards, notifications.
* Business mode: scanner (`mobile_scanner`) → scan preview → stamp / redeem; dashboard; programs; staff.
* Replace the in-memory demo repositories one feature at a time (auth → wallet → scanner → management).

## Phase 5 — Real OTP delivery 🔜 (2–3 days)
* Implement `IOtpSender` for the chosen channel (local Yemeni SMS gateway or WhatsApp Business Cloud API template message).
* Keep `LoggingOtpSender` for Development; select implementation from config (`Otp:Provider`).
* Budget: OTP is the main running cost — keep the hourly/phone limits.

## Phase 6 — Push notifications ⏳ (2 days)
* Firebase project → implement `IPushSender` with FCM HTTP v1 (service-account JSON in `*.Local.json`).
* Already wired: every notification is pushed after commit to all of the user's devices.

## Phase 7 — Hosting (no Docker / AWS) ⏳ (1 day) — see DEPLOY_MONSTERASP.md
* MonsterASP: SQL Server database + ASP.NET Core site, Staging and Production, WebDeploy publish profiles.
* Custom domain + HTTPS, `appsettings.Production.Local.json` on server, daily DB backup.

## Phase 8 — Hardening before pilot ⏳ (1 week)
* Integration tests with `WebApplicationFactory` + LocalDB (auth flow, scanner flow end-to-end).
* Audit log table for admin actions; permission catalog if the platform team grows.
* Rate-limit tuning with real traffic; review OWASP API Top 10; load test scanner endpoint.
* Backup/restore drill; log retention.

## Phase 9 — Pilot in Mukalla ⏳ (4–6 weeks)
* 5–10 businesses across the 5 categories, free trial.
* Track: active customers/week, stamps/business/day, redemption rate, revoke rate (fraud signal).
* Weekly feedback calls; fix friction in scanner flow first.

## Phase 10 — Growth ⏳
* Branches per business (stamp at any branch, per-branch reports).
* Campaigns: broadcast notification to a business's customers, double-stamp days, birthday reward.
* Referral rewards; reviews/ratings; map view.
* Prepaid packages (explicitly deferred decision).
* Web dashboard for owners; CSV export; analytics.
* Online subscription payment when a suitable Yemeni payment option exists.
