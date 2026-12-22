# CardLoyalty backend — data integrity and security audit

22 Dec 2026 · Backend `master` at `3c71f0f` (fixes in `2626d22`) · App fix in `feature/p11-api-client` at `6b59e1b`

## Summary

The database design is safe against accidental data loss. All 31 foreign keys are `RESTRICT`, so nothing can cascade-delete. Only five code paths ever hard-delete rows, and none of them touches loyalty history.

The audit found **10 real defects**. Three were security problems:

- Support staff could block admins.
- Blocked users kept access for up to 30 minutes.
- Parallel guesses could get past the sign-in code limit.

One was a genuine data overwrite: a business description was erased when it wasn't sent.

All 10 are fixed. Each fix is proven by a test that failed before the fix and passes after it. The final run passed **117 of 117 tests**, covering **84 of 84 endpoints** against a real SQL Server database.

**How it was tested.** Every test ran on its own throwaway LocalDB database (`CardLoyalty_ITG_<guid>`), dropped afterwards. The test factory refuses any other connection string. The dev database was reset to fresh demo data at the end. There is no production database yet.

## A. System coverage

| Item | Count |
|---|---|
| Database tables | 19, plus the EF migrations history table |
| Entities | 19 |
| Relationships (foreign keys) | 31: all one-to-many, 1 self-referencing (reversal → stamp), 0 cascading |
| Many-to-many | 0 (`BusinessMembers` is an explicit join entity with a role) |
| API endpoints | 84 (Admin 33, Me 14, Businesses 15, Loyalty 10, Catalog 6, Auth 5, Files 1) |
| Endpoints exercised by tests | 84 of 84 |
| New integrity tests written | 38 (`IntegrityTests` 32, `IntegrityCoverageTests` 6), plus a reusable kit |
| Test cases executed (final run) | 117 (63 unit + 54 integration) |
| Passed / failed / skipped | 117 / 0 / 0 |
| Baseline before fixes | 12 of the new tests failed, each a confirmed bug |
| SQL integrity checks run against the database | 15 |

**Test kit** (`tests/CardLoyalty.IntegrationTests/IntegrityKit.cs`):

- **Whole-database snapshots.** Every row of every table is captured, then a diff reports exactly which rows were added, removed or modified, and which columns changed.
- **Assertions on the diff.** `NothingRemoved`, `OnlyTables`, `OnlyModified` and `Empty`.
- **15 SQL checks.** They cover:
  - every foreign key enabled, trusted and non-cascading;
  - each card matches its program's business;
  - stamps stay within card size;
  - each transaction matches its card, and any branch belongs to the same business;
  - reversals link correctly, both ways;
  - each card's balance equals its latest ledger entry;
  - exactly one owner per business;
  - staff are never on another business's branch or a removed one;
  - reward thresholds are valid;
  - refresh-token chains are unique.
- **A `World` builder.** It creates fresh shops, staff and customers through the public API, so each test owns its data.

## B. Findings by severity

| # | Finding | Severity | Status |
|---|---|---|---|
| 1 | Support staff could block admin accounts and suspend or reactivate businesses | HIGH | Fixed |
| 2 | Blocked or demoted users kept full access until their token expired (30 min in production) | HIGH | Fixed |
| 3 | Parallel wrong sign-in codes could get past the 5-attempt limit | HIGH | Fixed |
| 4 | One refresh token used in parallel produced several sessions | MEDIUM | Fixed |
| 5 | Updating a business without a description erased the stored description | MEDIUM (data overwrite) | Fixed |
| 6 | Owners could adjust stamps for any user id, including their own cashiers | MEDIUM | Fixed |
| 7 | Re-activating a staff member ignored the plan's staff limit | MEDIUM | Fixed |
| 8 | The same payment could be recorded twice, adding a second subscription period | MEDIUM | Fixed |
| 9 | Duplicate keys and lost races returned 500 "unexpected error" | MEDIUM | Fixed |
| 10 | Undoing a mistaken stamp left the 30-minute cooldown running | MEDIUM | Fixed |
| 11–17 | Smaller issues (section F) | LOW | Open, documented |

No CRITICAL issue was found. No path could permanently delete loyalty history.

## C. Detailed bug report

### 1. Support could block admins and suspend businesses (HIGH)
- **Endpoints:** `POST /api/admin/customers/{id}/blocked` and `POST /api/admin/app/businesses/{id}/status`.
- **Tables:** `Users`, `RefreshTokens`, `Businesses`.
- **Root cause:** The older routes require the Admin policy for suspend and reactivate. The two newer routes only require platform staff, and the handlers never checked the caller's role or who was being blocked.
- **Reproduce:** Sign in as `support@cardloyalty.local` and block the admin's user id. The call succeeds and every admin session is revoked.
- **Expected:** 403. **Actual:** 200, admin locked out.
- **Data loss:** None, but an admin lockout and a business-suspension bypass.
- **Fix:** Both handlers now enforce the rule whatever the route. Support may block only users without a platform role, and suspend and reactivate are admin-only.
- **Code:** `AdminUsersAndDashboard.cs` (`AdminSetUserActiveHandler`), `AdminBusinesses.cs` (`AdminChangeBusinessStatusHandler`).
- **Test:** `Support_staff_cannot_block_admins_or_suspend_businesses`.

### 2. Blocked or demoted users kept access (HIGH)
- **Endpoints:** every authenticated endpoint.
- **Tables:** `Users`.
- **Root cause:** Role and identity came only from the sign-in token. Blocking a user revoked refresh tokens, but the current access token stayed valid for 30 minutes (120 in development).
- **Reproduce:** Block a cashier, then call `/api/me` or stamp a card with their existing token.
- **Expected:** refused. **Actual:** worked until the token expired.
- **Data loss:** A blocked cashier could keep stamping.
- **Fix:** The JWT `OnTokenValidated` hook now re-reads `IsActive` and `PlatformRole` with one primary-key lookup per request. If the account is disabled or the role changed, the request gets a 401, the app refreshes, and the new token carries the right role or is refused.
- **Code:** `ServiceExtensions.cs`.
- **Test:** `Blocked_or_demoted_users_lose_access_immediately`.

### 3. The sign-in code limit could be beaten in parallel (HIGH)
- **Endpoint:** `POST /api/auth/otp/verify`.
- **Tables:** `OtpCodes`.
- **Root cause:** The failed-attempt counter was read, incremented in memory, then saved. Parallel requests lost each other's updates.
- **Reproduce:** Send 15 wrong codes at once, then the right one.
- **Expected:** locked out. **Actual:** the right code still signed in.
- **Data loss:** Raises account-takeover risk.
- **Fix:** Attempts are counted with one atomic `UPDATE … WHERE FailedAttempts < max` before the code is checked. The code is consumed atomically, so it can sign in exactly once.
- **Code:** `VerifyOtp.cs`.
- **Test:** `Parallel_wrong_codes_cannot_get_past_the_attempt_limit`.

### 4. A refresh token forked into several sessions (MEDIUM)
- **Endpoint:** `POST /api/auth/refresh`.
- **Tables:** `RefreshTokens`.
- **Root cause:** Same read-then-save pattern as #3.
- **Reproduce:** Send 5 parallel refreshes with one token.
- **Expected:** 1 success. **Actual:** 5 valid new sessions.
- **Fix:** Rotation is now an atomic `UPDATE … WHERE RevokedAt IS NULL`. Only the request that wins gets a session.
- **Code:** `Sessions.cs` (`RefreshSessionHandler`).
- **Test:** `Parallel_refresh_of_one_session_yields_one_new_session`.

### 5. Updating a business erased its description (MEDIUM, data overwrite)
- **Endpoint:** `PUT /api/businesses/{id}`.
- **Tables:** `Businesses`.
- **Root cause:** `Description = request.Description?.Trim()` stored null whenever the field was left out. Address was already protected against this; description wasn't.
- **Reproduce:** Send a PUT without `description`.
- **Expected:** description kept. **Actual:** description wiped.
- **Data loss:** Yes, for any client that leaves the field out. Today's app always sends it, so real data was not hit.
- **Fix:** Left out (null) means keep; an empty string means clear.
- **Code:** `BusinessFeatures.cs` (`UpdateBusinessHandler`).
- **Test:** `Business_update_keeps_fields_not_sent_and_touches_only_that_row`. The snapshot diff confirms only that one row changed.

### 6. Owners could adjust stamps for anyone (MEDIUM)
- **Endpoint:** `POST /api/businesses/{id}/adjust`.
- **Tables:** `LoyaltyCards`, `StampTransactions`, `Notifications`.
- **Root cause:** The only check was that the user id exists.
- **Reproduce:** Adjust stamps for a stranger's user id.
- **Expected:** refused. **Actual:** a card was created, stamps were granted and the stranger was notified.
- **Fix:** The person must already hold a card at this business and must not be its active staff.
- **Code:** `CashierFeatures.cs` (`AdjustStampsHandler`).
- **Test:** `Owner_can_adjust_stamps_only_for_their_own_customers`.

### 7. Re-activating staff bypassed the plan limit (MEDIUM)
- **Endpoint:** `POST /api/staff/{id}/active`.
- **Tables:** `BusinessMembers`.
- **Reproduce:** Deactivate a cashier, add a new one into the freed slot, then reactivate the first.
- **Expected:** "plan limit reached". **Actual:** 4 active staff on a 3-staff plan.
- **Fix:** One shared staff-limit check is used by both "add" and "reactivate".
- **Code:** `StaffFeatures.cs`.
- **Test:** `Reactivating_staff_respects_the_plan_staff_limit`.

### 8. The same payment could be recorded twice (MEDIUM)
- **Endpoint:** `POST /api/admin/businesses/{id}/subscriptions`.
- **Tables:** `BusinessSubscriptions`.
- **Reproduce:** Submit the same payment reference twice, as with a double click.
- **Expected:** second refused. **Actual:** two paid periods for one payment.
- **Fix:** The same non-cancelled reference for the same business is refused. A cancelled one can be re-entered.
- **Code:** `AdminBusinesses.cs`.
- **Test:** `Recording_the_same_payment_twice_does_not_add_a_second_subscription`.

### 9. Duplicate keys and races answered 500 (MEDIUM)
- **Endpoints:** `PUT /api/me` (email taken), `POST /api/businesses/{id}/staff` (same phone added twice at once), `POST /api/admin/categories` (duplicate code), and any update that lost a race.
- **Root cause:** `DbUpdateException` fell through to "unexpected error".
- **Data loss:** None, because the database refused the write, but the app showed a crash message.
- **Fix:**
  - Unique violations (SQL 2601/2627) now return 409 with new code 1005 `DuplicateRecord`.
  - Concurrency conflicts return 409 with code 1004.
  - A taken email gets a clear field message.
  - The app maps 1004 to "try again" and 1005 to "already exists".
- **Code:** `ExceptionMiddleware.cs`, `Errors.cs`, `MeFeatures.cs`, and the Flutter `data_api/errors.dart`.
- **Tests:** `Using_an_email_that_is_taken_is_a_clean_refusal_not_a_crash` and `Adding_the_same_phone_as_staff_in_parallel_creates_one_member`.

### 10. Undo left the cooldown running (MEDIUM)
- **Endpoint:** `POST /api/transactions/{id}/undo`.
- **Tables:** `LoyaltyCards`.
- **Reproduce:** Stamp a card, undo, then stamp again.
- **Expected:** allowed. **Actual:** "stamped recently" for 30 minutes.
- **Fix:** After an undo, the last-stamp time goes back to the last stamp that still stands, so the real cooldown still applies.
- **Code:** `Loyalty.cs` (`RestoreLastStampAt`), `CashierFeatures.cs` (`UndoTransactionHandler`).
- **Test:** `Undoing_a_mistaken_stamp_lets_the_cashier_stamp_again_straight_away`.

*Also corrected:* the existing test `ApiTests.Counter_flow_scan_stamp_undo` read "the first wallet card". It had only passed because of bug #10, so it now looks the card up by id.

## D. Data integrity answers

**Can deleting any entity delete important related data?**
No. All 31 foreign keys are `RESTRICT`, verified in `sys.foreign_keys`. Only these rows are ever hard-deleted:
1. A staff membership row on staff removal. The user and every transaction they made are kept (tested).
2. A program's reward rows when its structure changes, only while no card exists yet (tested).
3. Expired visit sessions older than 1 day, sign-in codes older than 2 days and refresh tokens older than 30 days, by the hourly job (tested: nothing else changes).
4. Device tokens that the push service reports as invalid.

Branches, programs, businesses and users are never deleted: they are deactivated, archived or suspended, and their history stays (tested).

**Can updating any entity overwrite unrelated data?**
One case was found and fixed (#5). Every update the tests exercised was snapshot-checked. Only the target rows change, and in only the expected tables.

**Can creating records produce duplicates?**
- Unique indexes cover: phone, email, card per program per customer, membership per business, QR nonce per business, reward threshold per program, category code, refresh token and device token.
- Parallel tests confirmed one card, one visit, one redemption, one staff member and a consistent ledger.
- Payment duplicates are blocked in code (#8). See F-16 for the remaining double-click window.

**Can any operation create orphaned records?**
Not at the database level: every key is enforced and trusted. Two logical leftovers remain (F-12 and F-14): old logo and cover files, and pre-created staff accounts that never signed in.

**Are foreign-key relationships consistently maintained?**
Yes. None is disabled or untrusted. The cross-table business checks (card/program/business/transaction/branch) all pass on the demo data and after every test.

**Are transactions implemented correctly?**
Each handler writes with a single `SaveChanges`, which is one database transaction. The few multi-step handlers can at worst leave a harmless extra row: an empty card, a membership without its notification, or an action without its audit line. None can leave a balance that disagrees with its ledger; the ledger check passes everywhere.

**Are there any paths that could cause permanent data loss?**
None after fix #5.

**Are there inconsistencies already in the data?**
No. The seeded demo data passes all 15 checks (test `Seeded_demo_data_passes_every_integrity_check`).

**Security spot checks (all pass):**
- An owner or cashier of shop A was refused on 25 different read and write calls against shop B, and the database was byte-for-byte unchanged afterwards.
- Extra JSON fields (`platformRole`, `isActive`, `status`, `ownerUserId`) are ignored.
- SQL-injection strings in all 6 search endpoints change nothing. All queries are parameterised LINQ; there is no raw SQL.
- Reading or marking another user's notifications does nothing.
- Uploads with fake image bytes or an `.exe` name are refused.
- Invalid input (29 cases) and unknown ids (20 cases) are refused cleanly with no write and no 500.

## E. Endpoint coverage matrix

"Tested" means at least one test called the endpoint on a real database in the final run.

| Endpoint | Method | Database tables affected | Tested | Result | Severity |
|---|---|---|---|---|---|
| `/api/admin/stats` | GET | (read: counts across tables) | Yes | Pass | — |
| `/api/admin/app/businesses` | GET | (read) | Yes | Pass | — |
| `/api/admin/app/businesses/{businessId}/status` | POST | Businesses, BusinessSubscriptions, Notifications, AdminAuditEntries | Yes | Fail → fixed → Pass | HIGH (fixed) |
| `/api/admin/customers` | GET | Users, LoyaltyCards, BusinessMembers (read) | Yes | Pass | — |
| `/api/admin/customers/{userId}` | GET | (read) | Yes | Pass | — |
| `/api/admin/customers/{userId}/cards` | GET | (read) | Yes | Pass | — |
| `/api/admin/customers/{userId}/blocked` | POST | Users, RefreshTokens, AdminAuditEntries | Yes | Fail → fixed → Pass | HIGH (fixed) |
| `/api/admin/team` | GET | (read) | Yes | Pass | — |
| `/api/admin/programs` | GET | (read) | Yes | Pass | — |
| `/api/admin/programs/{programId}/status` | POST | LoyaltyPrograms, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/transactions` | GET | LoyaltyCards, StampTransactions (read) | Yes | Pass | — |
| `/api/admin/dashboard` | GET | (read) | Yes | Pass | — |
| `/api/admin/audit` | GET | (read) | Yes | Pass | — |
| `/api/admin/businesses` | GET | (read) | Yes | Pass | — |
| `/api/admin/businesses/{businessId}` | GET | (read) | Yes | Pass | — |
| `/api/admin/businesses/{businessId}/approve` | POST | Businesses, BusinessSubscriptions, Notifications, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/businesses/{businessId}/reject` | POST | Businesses, BusinessSubscriptions, Notifications, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/businesses/{businessId}/suspend` | POST | Businesses, BusinessSubscriptions, Notifications, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/businesses/{businessId}/reactivate` | POST | Businesses, BusinessSubscriptions, Notifications, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/businesses/{businessId}/subscriptions` | POST | BusinessSubscriptions, AdminAuditEntries | Yes | Fail → fixed → Pass | MEDIUM (fixed) |
| `/api/admin/businesses/{businessId}/subscriptions/{subscriptionId}/cancel` | POST | BusinessSubscriptions, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/users` | GET | (read) | Yes | Pass | — |
| `/api/admin/users/{userId}/active` | POST | Users, RefreshTokens, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/users/{userId}/platform-role` | POST | Users, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/categories` | GET | Categories (read) | Yes | Pass | — |
| `/api/admin/categories` | POST | Categories, AdminAuditEntries | Yes | Fail → fixed → Pass | MEDIUM (fixed) |
| `/api/admin/categories/{id}` | PUT | Categories, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/cities` | GET | Cities (read) | Yes | Pass | — |
| `/api/admin/cities` | POST | Cities, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/cities/{id}` | PUT | Cities, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/plans` | GET | SubscriptionPlans (read) | Yes | Pass | — |
| `/api/admin/plans` | POST | SubscriptionPlans, AdminAuditEntries | Yes | Pass | — |
| `/api/admin/plans/{id}` | PUT | SubscriptionPlans, AdminAuditEntries | Yes | Pass | — |
| `/api/auth/otp/request` | POST | OtpCodes | Yes | Pass | — |
| `/api/auth/otp/verify` | POST | OtpCodes, Users, RefreshTokens | Yes | Fail → fixed → Pass | HIGH (fixed) |
| `/api/auth/admin/login` | POST | Users, RefreshTokens | Yes | Pass | — |
| `/api/auth/refresh` | POST | RefreshTokens, Users | Yes | Fail → fixed → Pass | MEDIUM (fixed) |
| `/api/auth/logout` | POST | RefreshTokens | Yes | Pass | — |
| `/api/businesses` | POST | Businesses, BusinessMembers, Branches | Yes | Pass | — |
| `/api/businesses/{businessId}` | PUT | Businesses | Yes | Fail → fixed → Pass | MEDIUM (fixed) |
| `/api/businesses/{businessId}/resubmit` | POST | Businesses | Yes | Pass | — |
| `/api/businesses/{businessId}/images/{kind}` | POST | MediaFiles, Businesses | Yes | Pass (finding open) | LOW (open) |
| `/api/businesses/{businessId}/branches` | POST | Branches | Yes | Pass | — |
| `/api/businesses/{businessId}/branches/{branchId}` | DELETE | Branches, BusinessMembers | Yes | Pass | — |
| `/api/businesses/{businessId}/programs` | POST | LoyaltyPrograms, ProgramRewards | Yes | Pass | — |
| `/api/businesses/{businessId}/staff` | GET | BusinessMembers, Users (read) | Yes | Pass | — |
| `/api/businesses/{businessId}/staff` | POST | Users, BusinessMembers, Notifications | Yes | Fail → fixed → Pass | MEDIUM (fixed) |
| `/api/businesses/{businessId}/stats` | GET | LoyaltyCards, StampTransactions (read) | Yes | Pass | — |
| `/api/businesses/{businessId}/customers` | GET | LoyaltyCards, StampTransactions (read) | Yes | Pass | — |
| `/api/businesses/{businessId}/report` | GET | LoyaltyCards, StampTransactions (read) | Yes | Pass | — |
| `/api/businesses/{businessId}/transactions` | GET | LoyaltyCards, StampTransactions (read) | Yes | Pass | — |
| `/api/businesses/{businessId}/scan` | POST | VisitSessions, LoyaltyCards | Yes | Pass | — |
| `/api/businesses/{businessId}/adjust` | POST | LoyaltyCards, StampTransactions, Notifications | Yes | Fail → fixed → Pass | MEDIUM (fixed) |
| `/api/catalog/cities` | GET | (read: Businesses, Programs, Cities, Categories) | Yes | Pass | — |
| `/api/catalog/categories` | GET | (read: Businesses, Programs, Cities, Categories) | Yes | Pass | — |
| `/api/catalog/businesses` | GET | (read: Businesses, Programs, Cities, Categories) | Yes | Pass | — |
| `/api/catalog/businesses/{businessId}` | GET | (read: Businesses, Programs, Cities, Categories) | Yes | Pass | — |
| `/api/catalog/businesses/{businessId}/programs` | GET | (read: Businesses, Programs, Cities, Categories) | Yes | Pass | — |
| `/api/catalog/programs/{programId}` | GET | (read: Businesses, Programs, Cities, Categories) | Yes | Pass | — |
| `/api/files/{id}` | GET | MediaFiles (read) | Yes | Pass | — |
| `/api/cards/{cardId}` | GET | LoyaltyCards (read) | Yes | Pass | — |
| `/api/cards/{cardId}/history` | GET | StampTransactions (read) | Yes | Pass | — |
| `/api/cards/{cardId}/stamps` | POST | LoyaltyCards, StampTransactions, Notifications, VisitSessions (read) | Yes | Pass | — |
| `/api/cards/{cardId}/redemptions` | POST | LoyaltyCards, StampTransactions, Notifications | Yes | Pass | — |
| `/api/transactions/{transactionId}/undo` | POST | LoyaltyCards, StampTransactions, Notifications | Yes | Fail → fixed → Pass | MEDIUM (fixed) |
| `/api/programs/{programId}` | PUT | LoyaltyPrograms, ProgramRewards | Yes | Pass | — |
| `/api/programs/{programId}/status` | POST | LoyaltyPrograms, ProgramRewards | Yes | Pass | — |
| `/api/staff/{memberId}/active` | POST | BusinessMembers | Yes | Fail → fixed → Pass | MEDIUM (fixed) |
| `/api/staff/{memberId}/branch` | POST | BusinessMembers | Yes | Pass | — |
| `/api/staff/{memberId}` | DELETE | BusinessMembers | Yes | Pass | — |
| `/api/me` | GET | Users | Yes | Pass | — |
| `/api/me` | PUT | Users | Yes | Fail → fixed → Pass | MEDIUM (fixed) |
| `/api/me/devices` | POST | DeviceTokens | Yes | Pass | — |
| `/api/me/qr-token` | GET | (read) | Yes | Pass | — |
| `/api/me/memberships` | GET | (read) | Yes | Pass | — |
| `/api/me/businesses` | GET | (read) | Yes | Pass | — |
| `/api/me/activity/today` | GET | (read) | Yes | Pass | — |
| `/api/me/cards` | GET | LoyaltyCards | Yes | Pass | — |
| `/api/me/cards` | POST | LoyaltyCards | Yes | Pass | — |
| `/api/me/transactions` | GET | LoyaltyCards, StampTransactions (read) | Yes | Pass | — |
| `/api/me/notifications` | GET | Notifications | Yes | Pass | — |
| `/api/me/notifications/unread-count` | GET | Notifications | Yes | Pass | — |
| `/api/me/notifications/{id}/read` | POST | Notifications | Yes | Pass | — |
| `/api/me/notifications/read-all` | POST | Notifications | Yes | Pass | — |

## F. Final recommendations

**Immediate critical fixes:** none left. Findings 1–10 are fixed, tested and pushed.

**High-priority fixes before the pilot** (all LOW severity today):

- **F-11 Audit log written separately.** The audit line is written in a second save after the admin action. If that save fails, the action stands without a log entry. *Recommendation:* write both in one transaction.
- **F-12 Replaced logos and covers are kept.** The old `MediaFiles` row and file are never removed when a logo or cover is replaced. Storage grows; nothing is lost. *Recommendation:* a clean-up job for files no business references.
- **F-13 Plan limits can be exceeded by one.** Limits on staff, active programs and pending registrations are checked and then inserted, so two simultaneous requests can exceed a limit by one. *Recommendation:* re-check inside a serializable transaction, or accept for now.

**Recommended improvements:**

- **F-14 Removed staff can count as customers.** Removing a pre-created cashier who never signed in leaves their user row, which the admin then counts as a customer.
- **F-15 Program lock race.** The program structure lock and the first card being issued are not atomic (a rare race).
- **F-16 Payment double-click window.** The duplicate-payment check is in code only. A filtered unique index on (BusinessId, PaymentReference) would close the double-click window.
- **F-17 Extra database query per request.** The access check (#2) adds one primary-key query per authenticated request. That's fine at pilot scale; add a 30-second cache if traffic grows.

**Additional tests needed (not done in this audit):**

- **Injected failures.** Exceptions thrown inside handlers mid-operation, and SMS/WhatsApp/push outages during a request, were reviewed in the code but not simulated. The code shows push is sent only after the database commit, so a push failure cannot undo a stamp.
- **Load and performance.** No load test, query-plan review or N+1 analysis was run. Concurrency was tested only with bursts of 4–15 simultaneous requests for correctness. Indexes exist on every hot path: cards by customer and business, transactions by card, business, customer and staff, and members by user.
- **Restore test.** Restoring a backup into a fresh database and re-running the 15 integrity checks belongs on the pre-launch checklist.

## Evidence

- **Baseline run (before fixes):** `artifacts/audit-baseline-v13.txt` on the laptop. 12 failures, one per bug.
- **Final runs:** `v18`, then `v19` after the coverage tests were added. 117 of 117 tests passed.
- **Commits:** backend `2626d22` (fixes + 32 tests) and `3c71f0f` (6 coverage tests), both on master and develop. App `6b59e1b` on `feature/p11-api-client`.
