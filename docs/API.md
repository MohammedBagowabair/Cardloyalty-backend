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
* Paged results: `{ items, page, pageSize, totalCount, totalPages, hasNextPage, hasPreviousPage }`.
* Dates are UTC ISO-8601. Convert to local in the app.

## Authentication

| Method | Path | Body | Notes |
|---|---|---|---|
| POST | `/api/auth/otp/request` | `{ phoneNumber }` | Accepts `77…`, `077…`, `+967…`, Arabic digits. Returns `isRegistered` → ask for name if false |
| POST | `/api/auth/otp/verify` | `{ phoneNumber, code, fullName?, deviceName? }` | Returns tokens + `user` (with `memberships`) + `isNewUser` |
| POST | `/api/auth/refresh` | `{ refreshToken, deviceName? }` | **Rotates**: store the new refresh token |
| POST | `/api/auth/logout` | `{ refreshToken }` | |
| POST | `/api/auth/admin/login` | `{ email, password }` | Platform staff only |

## Me (any signed-in user)

| Method | Path | Notes |
|---|---|---|
| GET | `/api/me` | Profile + `memberships[]` → show "Business mode" if not empty |
| PUT | `/api/me` | `{ fullName, email?, cityId?, preferredLanguage }` |
| POST | `/api/me/devices` | `{ token, platform: "android" }` (FCM token) |
| GET | `/api/me/qr-token` | `{ token, expiresAt, lifetimeSeconds }` — render as QR, refresh ~10 s before expiry |
| GET | `/api/me/cards` | Wallet: progress, next reward, available reward count |
| GET | `/api/me/cards/{cardId}` | Card + last 50 stamps + rewards |
| GET | `/api/me/rewards?status=available` | |
| GET | `/api/me/notifications?unreadOnly=true` · `/unread-count` · POST `/{id}/read` · POST `/read-all` | |

## Catalog (public)

`GET /api/catalog/cities` · `GET /api/catalog/categories` · `GET /api/catalog/businesses?cityId=&categoryId=&search=&page=` · `GET /api/catalog/businesses/{id}`

## Business mode

Roles: **O** owner, **M** manager, **C** cashier.

| Method | Path | Roles | Notes |
|---|---|---|---|
| POST | `/api/businesses` | any user | Register → `pendingApproval` (user becomes owner) |
| GET | `/api/businesses/{id}` | O M C | Includes `myRole`, status, subscription |
| PUT | `/api/businesses/{id}` | O M | |
| POST | `/api/businesses/{id}/resubmit` | O | After rejection |
| POST | `/api/businesses/{id}/images/logo` · `/cover` | O M | multipart `file` (jpg/png/webp ≤ 2 MB) |
| GET | `/api/businesses/{id}/dashboard` | O M | Today, 7 days, 14-day series, staff activity |
| GET/POST | `/api/businesses/{id}/programs` | GET: O M C · POST: O M | |
| PUT | `/api/businesses/{id}/programs/{pid}` | O M | Structure locked once cards exist (code 4004) |
| POST | `/api/businesses/{id}/programs/{pid}/activate` · `/deactivate` | O M | |
| GET/POST | `/api/businesses/{id}/staff` | O M | Add by phone: `{ phoneNumber, fullName, role: "cashier" }` |
| PUT | `/api/businesses/{id}/staff/{memberId}` | O M | `{ role, isActive }` |
| GET | `/api/businesses/{id}/transactions` | O M C | Cashier sees own only |
| GET | `/api/businesses/{id}/customers?search=` | O M | |

### Scanner (cashier screen)

| Method | Path | Body |
|---|---|---|
| POST | `/api/businesses/{id}/scanner/scan` | `{ qrToken }` → customer, `programs[]` (`canStampNow`, `blockedReasonCode`, `nextStampAllowedAt`), `availableRewards[]` |
| POST | `/api/businesses/{id}/scanner/stamps` | `{ qrToken, programId, quantity, note? }` → new balance + `unlockedRewards[]` |
| POST | `/api/businesses/{id}/scanner/redeem` | `{ qrToken, rewardId }` |
| POST | `/api/businesses/{id}/scanner/revoke` | `{ transactionId, reason }` |
| POST | `/api/businesses/{id}/scanner/adjust` | `{ customerId, programId, quantity (±), note }` (O M) |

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
| 6002 / 6003 | Reward not available / expired | |
