# Test accounts and test plan (Development)

Everything here works on your PC with **no SMS, no Firebase and no hosting**: in Development every sign-in
code is **123456**, codes are written to the API log instead of being sent, and push is off.

Start the API (`./scripts/dev.ps1 run`, or the runner's `start_api`). On an empty database it creates all of
this by itself. To start again from scratch: `drop_dev_db`, then `start_api`.

## Accounts

Sign in on the phone with the number (without +967), code `123456`.

| Who | Phone | Business | Notes |
|---|---|---|---|
| **Customer (main tester)** | 770000003 | — | Cafe card at 3 stamps; juice card at 4 stamps with a reward waiting |
| Owner | 770000001 | مقهى الكورنيش (cafe, 2 branches) | Also has a draft program "بطاقة الكيك" to activate |
| Cashier | 770000002 | مقهى الكورنيش | |
| Cashier | 770000004 | مقهى الكورنيش | |
| Owner | 770000011 | عصائر الريان (juice) | |
| Cashier | 770000012 | عصائر الريان | |
| Owner | 770000021 | برجر البحر (fast food) | |
| Cashier | 770000022 | برجر البحر | |
| Owner (no cashiers) | 770000031 | صالون الأناقة (barber) | Owner stamps himself |
| Owner | 770000041 | مغسلة النظافة (car wash) | Up to 4 stamps per visit |
| Cashier | 770000042 | مغسلة النظافة | |
| Owner | 770000051 | حلويات السعادة | **Pending approval** — approve it from the admin app |
| Owner | 770000061 | كافيه القمر | **Suspended** — stamping is refused |
| Customers | 770100101 … 770100110 | — | Two weeks of visits; 108–110 are the fraud examples |

Admin web app (`apps/admin`, `flutter run -d chrome --target lib/main_api.dart`) — sign in by phone:

| Who | Phone | Email login (API) | Can |
|---|---|---|---|
| Super admin | 770000000 | admin@cardloyalty.local / Admin@12345 | Everything |
| Support | 770000009 | support@cardloyalty.local / Support@12345 | Read, approve businesses, block customers; not programs or catalog |

## Program rules in the demo data

| Business | Card | Rewards | Per visit | Wait between visits |
|---|---|---|---|---|
| مقهى الكورنيش | 10 | 5 cookie, 10 coffee | 3 | 1 minute |
| عصائر الريان | 8 | 4 ice cream, 8 juice | 2 | 30 minutes |
| برجر البحر | 6 | 6 burger | 1 | 60 minutes |
| صالون الأناقة | 5 | 5 haircut | 1 | 2 hours |
| مغسلة النظافة | 10 | 5 polish, 10 wash | 4 | 30 minutes |

## Test plan (two phones + admin web)

Automated versions of these run with `verify` (`tests/CardLoyalty.IntegrationTests/ScenarioTests.cs`).

**Customer (phone A, 770000003)**
1. Wallet shows the cafe and juice cards; history and inbox (2 messages) are filled.
2. Discover shows 5 businesses; each category filter shows its business; the suspended and pending ones do not.
3. "My code" shows a QR that changes before its countdown ends.

**Cashier (phone B, 770000002)**
4. Scan phone A → the cafe card opens at 3 stamps. Add 2 → 5, the cookie reward appears. Redeem it.
5. Try another stamp at once → "wait" message (1-minute cooldown). After a minute, scan again and stamp.
6. Undo the last stamp within 5 minutes → stamps go back. After 5 minutes, undo is refused.
7. Sign in as 770000012 (juice) → scan phone A → redeem the waiting ice-cream reward.

**Owner (phone B, 770000001)**
8. Dashboard and report show two weeks of stamps; customers list; staff list with 2 cashiers.
9. Activate the draft "بطاقة الكيك" program; it then appears for customers.
10. Add a cashier by phone (e.g. 770000099), then sign in with that number and scan.

**Admin web (770000000)**
11. Dashboard numbers; pending business "حلويات السعادة" → approve → its owner (770000051) activates the program.
12. Transactions → "flagged only" shows a large visit, frequent visits and an undone stamp.
13. Block customer 770100105 → that phone can no longer sign in; unblock.
14. Audit log lists the approve and block actions.
15. Sign in as support (770000009): can approve and block, cannot pause programs.

**Suspended business**
16. 770000061 scans phone A → "business not active".
