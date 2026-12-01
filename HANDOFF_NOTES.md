# Handoff notes for Claude (from Instinct, 2026-12-01 ~10:00 IST)

Repo: github.com/harishpixous-commits/Pixcart-ecomerce
Two parallel implementations, kept in lockstep: Python/FastAPI + Postgres and .NET 10 + Dapper + MySQL (+ Angular storefront, Flutter apps).

## Rules Harish set for this project

- Work and push on `instinct/*` branches only. NEVER touch `main` or `dotnet-angular`. No deploy, no live site.
- Payments and AI features: simulators or free modes only. No live providers, no paid use, without his explicit approval.
- Company repos (PixoustechIndia-org Pix-ShopCart_Web/Mobile) are Claude's. Instinct never touches them.
- Every feature or fix lands in BOTH stacks with the same options and same error codes. API and UI parity.
- A new .NET route needs its route-guards.json entry and query/body rules in the same commit.
- Never reuse an exposed token. No secrets in chat. Never delete code. No uncompiled Flutter.
- Do NOT merge `instinct/python-roles` into `instinct/python-advanced` (explicit instruction).
- Evidence before calling anything complete: real test runs, live API checks against the database, exact numbers, fail-before proof for bug fixes. Compile-clean is not "working".

## Branch map (as of 2026-12-01 10:00 IST, verified by ls-remote)

Continue from these:

- .NET: `instinct/dotnet-alerts-double-worker` @ 1d3299e00f99537886809ad0525c3473dac2ba03 (497 tests passing). You MUST ALSO merge or cherry-pick `instinct/dotnet-refund-unknown-gw` @ d387fc93b3e197da71ffc7d060972375c55e91c4 (478 tests passing): the two .NET branches diverged from `instinct/continue` @ 4be1728, and the refund fix is not in the alerts branch.
- Python: `instinct/python-refund-unknown-gw` @ 7bfe48a3b78dba4c841309b114b324a8cc8bb26e (471 tests passing). Linear on top of `instinct/python-advanced` @ 229aff6; the refund fix is included.

Other Instinct branches:

- `instinct/dotnet-roles` @ 6371448c, `instinct/python-roles` @ 989c8f1: roles/permissions work, kept separate per Harish. See "Open decisions" (role tick-bug).
- `instinct/flutter-takeover` @ 07f0635: Flutter port, not compiled/verified.
- `instinct/port-auth`, `instinct/port-catalog`, `instinct/port-commerce`, `instinct/port-web-core`: earlier .NET port stages, superseded by the continue branches.
- `instinct/python-review-report-422` @ fb9f98a: review report branch.
- `instinct/test-results*` : archived suite outputs, not code.
- `instinct/continue` @ 4be1728: older .NET continuation point (store pickup hardening), ancestor of the two current .NET branches.
- `instinct/integrated` @ 6db557c: older integration branch.

## Exact test results (latest full runs)

- Python: 471 passed, 0 failed at 7bfe48a3b78dba4c841309b114b324a8cc8bb26e.
- .NET: 478 passed, 0 failed (91 classes) at d387fc93b3e197da71ffc7d060972375c55e91c4.
- .NET: 497 passed, 0 failed at 1d3299e00f99537886809ad0525c3473dac2ba03 (478 via 8 shared batches + 19 via a supplementary batch of the 10 classes unique to that branch).

## Bugs found and fixed (pushed)

- Refund resolution: a payment webhook whose gateway provider string is unknown left the refund stuck. Fixed so the unknown-provider path follows the normal retry/failed flow. Python 7bfe48a, .NET d387fc9. Verified live 9/9 per stack: webhook processed/failed by provider_refund_id, dedup by event id, notify-once, admin retry re-fires the worker (attempts 0 -> 1), admin settle `manual:{method}:{ref}`, duplicate settle 409 `reference_used`, invalid status 409, bad signature 400.
- Alerts (.NET): duplicate back-in-stock and price-drop notifications because the scheduler was registered twice. Fixed by registering once, 1d3299e.

## Live-verified sweeps (all BOTH stacks, API exercised then recomputed straight from DB tables, test rows cleaned up)

- provider_refund_id refund resolution: 9/9 each stack (above).
- Exports under load: .NET 16 concurrent requests all 200, Python 12 concurrent all 200; row counts exact vs DB; same-query CSVs byte-identical across stacks. Note: TCS export needs `?month=YYYY-MM`, 400 without it is correct behavior.
- Payout batching: exact paise vs ledger recompute, idempotent rerun (no double-pay).
- Account data export (DPDP): both stacks.
- Admin dashboard: 19/19 KPI keys both stacks. Admin analytics: all 28 KPI keys both stacks.
- Gift cards: 8/8 each stack (issue, balance, partial + full redeem, expired-coupon balance restore, void; error codes gift_cards_off, invalid_amount, balance_too_low, card_unavailable).
- Support tickets: 9/9 each stack (create 201 with TK number, ack due 48h / resolve due 30d per Consumer Protection Rules 2020, invalid category rejected, admin reply sets awaiting_customer + acknowledged_at, customer reply reopens to open, rating blocked before resolved (ticket_not_resolved), rate once (already_rated on second), close then reply blocked (ticket_closed), grievance ticket gets priority high, message ordering customer/staff).

## Half-done or untested (do not trust, verify first)

- Coupons: verified live = create, duplicate code 409 code_taken, value/combo validation, exact 10% quote discount vs recompute (half-up paisa rounding), min_order error amount, wrong-code error + coupon-miss rate limit rows, batch generate (single-use copies hidden from checkout list), checkout list filtering. NOT yet verified live: coupon_expired and coupon_exhausted paths (my test inserts into the coupons table failed on the id column, harness issue not a product signal), bxgy / volume / bundle / freeship kinds end to end, seller-funded coupons, redemption recorded on order placement and released on cancel/return.
- Seller-side surfaces (seller dashboard, seller payouts view, product approval flow): not yet exercised.
- Customer journey end to end with the payment simulator (search, cart, coupon, checkout, order tracking, return request): not yet done. Note the Python seed DB starts with 0 orders.
- Storefront UI/UX pass (Angular): not started.
- Flutter (`instinct/flutter-takeover`): uncompiled, screens question is with Harish.
- Coupon kinds percent/flat have suite coverage; the untested list above is about live API verification, so treat it as the next verification target, not necessarily a bug list.

## Known issues and environment notes

- .NET admin login is rate limited (429, 10 per 15 min). Reuse tokens. Restarting the .NET API invalidates issued user tokens.
- Demo DB trap: loading `db/pixcart_demo_db.sql` over an already-migrated MySQL database resets schema_versions to V001-V004 and only replaces its own tables; the migrator then crashes on restart. Always load the dump into a FRESH database, then let the migrator apply V005-V048. Proven clean on a fresh load (48 schema_versions).
- The .NET API currently runs against MySQL database `pixcart_demo` (the old mixed-vintage `pixcart` DB was dropped).
- Python seed DB: 3 approved sellers, 26 products / 47 variants, customer phone 9999900001, 0 orders, admin created via scripts/create_admin.
- Address state_code is the GST 2-digit code ("33" = Tamil Nadu). OTP verify body field is `code`; dev OTP comes back as `dev_otp` in the request response.
- Python error JSON shape: `{"error": {"code": ...}}`.

## How to run the suites

Python (FastAPI, pytest):

- Postgres 14 on port 5433, database `pixsweep` created with UTF8 encoding from template0 (the pg step of the env script does this).
- `DATABASE_URL=postgresql+asyncpg://postgres:postgres@localhost:5433/pixsweep`, `RUN_JOBS=false`.
- Setup: python3.12 venv, pip install -r requirements, `alembic upgrade head` (head 0072), `scripts/seed --demo`, `scripts/create_admin` (admin@pixcart.in / Admin@123456).
- Run API on port 8000. Run pytest from the backend directory.

.NET 10 (xunit, Dapper, MySQL):

- MySQL on port 3307 (root / pixcart). Fresh database `pixcart_demo`: load `db/pixcart_demo_db.sql` unmodified, start the API so the migrator applies V005-V048. Demo admin admin@pixcart.in / PixCart@Demo2026.
- API on port 8100. On a 2 GB box run the test classes in batches (the session used 8 shared batches); running everything at once can OOM.
- Do not run MySQL-heavy and Postgres-heavy work at the same time on a 2 GB box.

## Open decisions waiting on Harish (do not guess these)

1. Role tick-bug symptom on the roles branches (details were reported to him; awaiting his reproduction/answer).
2. Pickup fee behavior (question with him).
3. Draft orders and subscribe-and-save: implementation direction held, asked, no reply yet.
4. Flutter screens question (uncompiled Flutter held).

## What to do next, priority order (was the active work order when handoff happened)

1. Finish coupons live verification both stacks: coupon_expired / coupon_exhausted, bxgy / volume / bundle / freeship kinds, seller-funded coupons, redemption on placement and release on cancel/return.
2. Seller-side surfaces both stacks: seller dashboard, seller payouts view, product approval flow.
3. Customer journey end to end both stacks with the payment simulator only: search, cart, coupon, checkout, order tracking, return request. Create orders via the API; the Python seed DB starts empty.
4. Storefront UI/UX improvement pass (Angular), screenshots as proof.
