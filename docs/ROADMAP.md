# Zero → Hero roadmap

Status legend: ✅ done · 🟡 code done, needs your account or keys · ⏳ later. Phase numbers match the
implementation plan doc.

## Phase 1 — Foundation and core ✅
Clean Architecture (.NET 10, SQL Server, EF Core 10), phone + OTP login, rotating refresh tokens, admin login,
businesses with approval and trials, programs, staff, counter flow, reports, notifications, admin API, docs.

## Phase 2 — Run locally ✅ · publish 🟡
* `InitialCreate` migration committed; the API runs on LocalDB with demo data; full smoke test passes.
* Aligned with the mobile app's rules: draft/active programs, branches, visit after scan, cards stop when full,
  per-stage redemption, 5-minute undo.
* 🟡 Push to GitHub once the empty repo `Cardloyalty-backend` exists; then turn on branch protection.

## Phase 3 — Connect the Flutter app ✅
* `packages/data_api` in the Flutter repo implements every repository over HTTP (token refresh, error codes →
  app rules), `main_api.dart` + `scripts/build_apk_api.ps1` build an APK that talks to this PC.

## Phase 4 — Real OTP delivery 🟡
* `OtpDelivery:Provider` = `WhatsApp` (Meta Cloud API authentication template) or `HttpSms` (any HTTP gateway,
  body template with `{phone}`, `{phoneLocal}`, `{message}`); `Log` stays for Development.
* 🟡 Choose the channel, get the account, and test on Yemen Mobile, Sabafon and YOU numbers.

## Phase 5 — Push notifications 🟡
* `FcmPushSender` (FCM HTTP v1, service-account JWT, token cached) turns on when `Firebase:ServiceAccountPath` is
  set; tokens Firebase reports as unregistered are deleted.
* 🟡 Create the Firebase project; then add `firebase_messaging` to the app and register the token with
  `POST /api/me/devices`.

## Phase 6 — Admin panel ✅
* The Flutter admin web app (`apps/admin`, `main_api.dart`) runs on `/api/admin/*`: stats, businesses
  (approve, reject, suspend, reactivate), customers (block), team, programs (pause/activate), transactions with
  fraud flags, audit log, cities and categories. Payments and plans: `/api/admin/businesses/{id}/subscriptions`,
  `/api/admin/plans` (no screen yet).
* ⏳ Announcements and support tickets are not on the server yet (the app shows empty lists).

## Phase 7 — Staging and production 🟡
* `scripts/deploy.ps1` (tests → WebDeploy → `/health`), `scripts/new-secrets.ps1`, Staging and Production
  `appsettings.*.Local.json.example`. See `DEPLOY_MONSTERASP.md`.
* 🟡 Create the MonsterASP sites and databases, upload the settings, download the publish profiles.

## Phase 8 — Hardening ✅ (mostly)
* Integration tests (`tests/CardLoyalty.IntegrationTests`): the real API on a fresh LocalDB database — envelope,
  refresh rotation and reuse, counter flow, visit rule, admin approval + audit, admin app endpoints.
* Admin audit log (`AdminAuditEntries`, `GET /api/admin/audit`) for every admin change, passwords removed.
* CI: LocalDB started for integration tests; fails on vulnerable NuGet packages.
* Load check on this PC: 50 requests/s for 20 s on the customer endpoints, 0 errors, p95 6 ms.
* ⏳ Restore drill once Production backups exist; OWASP API Top 10 review before the pilot.

## Phase 9 — Pilot in Mukalla ⏳
5–10 businesses on a free trial; weekly numbers (active customers, stamps per business per day, redemption and
undo rates); fix counter friction first.

## Phase 10 — Growth ⏳
Campaigns (message all customers, double-stamp days, birthday rewards), referrals, reviews, map, prepaid packages,
owner web dashboard, online payments. Branches are already in.
