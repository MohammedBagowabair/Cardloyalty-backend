# API guide (for the Flutter app and the admin panel)

Base URL: `http://<host>:5080` (dev). Swagger: `/swagger` (Development & Staging only).

## Conventions

* JSON, camelCase, enums as camelCase strings (`"pendingApproval"`, `"cashier"`).
* Every response — success or error — has the same envelope:

```json
{ "code": 0, "message": "Success", "content": { ... }, "error": null }
```

* `code != 0` → error. Switch on `code` in the app; show `message` (Arabic by default, English with `Accept-Language: en`).
  `error` carries details, e.g. validation `{ "phoneNumber": ["..."] }` or `{ "nextAllowedAt": "...", "remainingToday": 2 }`.
* Auth header: `Authorization: Bearer <accessToken>`. On `401` call `POST /api/auth/refresh` once, then retry; if refresh fails → sign out.
* Paged results: app endpoints return `{ items, total }`; admin and notification lists return `{ items, page, pageSize, totalCount, totalPages, ... }`.
* Dates are UTC ISO-8601. Convert to local in the app.

## Authentication

| Method | Path | Body | Notes |
|---|---|---|---|
| POST | `/api/auth/otp/request` | `{ phoneNumber }` | Accepts `77…`, `077…`, `+967…`, Arabic digits. Returns `isRegistered` → ask for name if false |
| POST | `/api/auth/otp/verify` | `{ phoneNumber, code, fullName?, deviceName? }` | Returns tokens + `user` + `isNewUser` |
| POST | `/api/auth/refresh` | `{ refreshToken, deviceName? }` | **Rotates**: store the new refresh token |
| POST | `/api/auth/logout` | `{ refreshToken }` | |
| POST | `/api/auth/admin/login` | `{ email, password }` | Platform staff only |

## Me (any signed-in user)

| Method | Path | Notes |
|---|---|---|
| GET / PUT | `/api/me` | `UserDto`; PUT `{ fullName, email?, cityId?, preferredLanguage? }` (null = unchanged) |
| GET | `/api/me/qr-token` | `{ token, expiresAt, lifetimeSeconds }` — show as QR, fetch again before it expires |
| GET | `/api/me/memberships` | Staff records (owner/manager/cashier) with `businessId`, `branchId`, `role` |
| GET | `/api/me/businesses` | Businesses the user owns |
| GET | `/api/me/activity/today` | Cashier's own transactions today |
| GET / POST | `/api/me/cards` | Wallet; POST `{ programId }` joins (idempotent) |
| GET | `/api/me/transactions?type&from&to&offset&limit` | `{ items, total }` |
| POST | `/api/me/devices` | `{ token, platform }` push token |
| GET | `/api/me/notifications` · `/unread-count` · POST `/{id}/read` · `/read-all` | |

## Catalog (public; signed-in staff also see their drafts)

`GET /api/catalog/cities` · `/categories` (`code` = cafe, juiceDessert, fastFood, barberSalon, carService) ·
`/businesses?category&cityId&search&offset&limit` · `/businesses/{id}` · `/businesses/{id}/programs` · `/programs/{id}`

## Business mode

| Method | Path | Who | Notes |
|---|---|---|---|
| POST | `/api/businesses` | any user | `{ name, category, cityId, phone, description?, address? }` → pendingApproval + main branch |
| PUT | `/api/businesses/{id}` | owner/manager | same fields |
| POST | `/api/businesses/{id}/resubmit` | owner | after rejection |
| POST | `/api/businesses/{id}/images/{logo\|cover}` | owner/manager | multipart `file` |
| POST / DELETE | `/api/businesses/{id}/branches[/{branchId}]` | owner/manager | `{ name, address, latitude?, longitude? }` |
| POST | `/api/businesses/{id}/programs` | owner/manager | `{ name, stampsRequired 3–30, stages[{stampCount,title,description}], maxStampsPerVisit 1–5, cooldownMinutes, maxStampsPerDay }` → draft |
| PUT | `/api/programs/{id}` | owner/manager | card size and stages locked once customers hold cards (4004) |
| POST | `/api/programs/{id}/status` | owner/manager | `{ status: draft\|active\|paused\|archived }` (plan limit 3007) |
| GET / POST | `/api/businesses/{id}/staff` | owner/manager | POST `{ name, phone, branchId?, role? }` |
| POST | `/api/staff/{id}/active` · `/api/staff/{id}/branch` · DELETE `/api/staff/{id}` | owner/manager | |
| GET | `/api/businesses/{id}/stats` · `/customers` · `/report?days=7` · `/transactions?customerId&type&from&to` | owner/manager | |
| POST | `/api/businesses/{id}/adjust` | owner/manager | `{ customerId, programId, quantity (+/-), note }` |

### Counter (cashier screen)

1. `POST /api/businesses/{id}/scan { qrToken }` → `{ customer, cards[], visitExpiresAt }`. Opens a 10-minute visit and creates
   cards for active programs the customer has not joined. The same code cannot open a visit for another cashier (5003).
2. During the visit: `POST /api/cards/{cardId}/stamps { count, branchId? }` and
   `POST /api/cards/{cardId}/redemptions { stageStampCount, branchId? }` → `{ details, transaction }`. Without a visit: 5013.
3. `POST /api/transactions/{txId}/undo` within 5 minutes (stamps only; cashiers their own) → card details.

Card rules match the app: stamps stop at the card size (5011) until the final stage is redeemed, which restarts the card;
middle stages are redeemed once per cycle; cooldown between stamps per card (5005).

## Admin panel

`GET /api/admin/dashboard` · `GET /api/admin/businesses?status=pendingApproval` · `GET /api/admin/businesses/{id}` ·
`POST …/{id}/approve` · `POST …/{id}/reject {reason}` · `POST …/{id}/suspend {reason}` · `POST …/{id}/reactivate` ·
`POST …/{id}/subscriptions {planId, periods, amountPaidYer, paymentReference}` · `POST …/{id}/subscriptions/{sid}/cancel` ·
`GET /api/admin/users` · `POST /api/admin/users/{id}/active {isActive}` · `POST /api/admin/users/{id}/platform-role {role, email, password}` ·
`GET/POST/PUT /api/admin/categories` · `/cities` · `/plans`

Support can read everything and approve/reject businesses; all other writes need Admin.

## Error codes (most used)

| Code | Meaning | App action |
|---|---|---|
| 1000 | Validation | Show field errors from `error` |
| 1003 | Not signed in | Refresh token / sign in |
| 1004 | Concurrency | Retry silently once |
| 2002 / 2003 | OTP cooldown / too many | Show countdown (`error.retryAfterSeconds`) |
| 2004 / 2005 / 2006 | OTP wrong / expired / locked | |
| 2009 | Session expired | Sign out |
| 3002 | Business not active | Show status screen |
| 3007 | Plan limit | Upsell |
| 3008 | Subscription expired | Ask owner to renew |
| 4004 | Program structure locked | Suggest new program |
| 5002 | QR expired | Ask customer to refresh |
| 5003 | QR already used | Rescan |
| 5004 | Own card | |
| 5005 / 5006 | Cooldown / daily limit | Show `error.nextAllowedAt` |
| 5011 | Card full | Redeem the final reward |
| 5012 | Undo window over | |
| 5013 | No open visit | Scan the customer first |
| 6002 | Reward not available | |
