# Nordic Hearth Close

Portfolio demo: an ASP.NET Core (.NET 10) service that receives signed
`payment.succeeded` webhooks from the fictitious Nordic Hearth restaurant and stores
each paid order exactly once in PostgreSQL. Payments are simulated. This is not a
cash register system (kassasystem), and nothing is sent to any authority.

## Run locally

Requirements: .NET SDK 10, Docker, PowerShell. The commands below run from the
repository root. PostgreSQL is published on port 5433, so it does not clash with a
local PostgreSQL on 5432.

```powershell
# 1. PostgreSQL in Docker (choose your own local password)
$env:POSTGRES_PASSWORD = '<local-password>'
docker run -d --name nordic-hearth-close-postgres `
  -e POSTGRES_PASSWORD=$env:POSTGRES_PASSWORD -e POSTGRES_DB=nordic_hearth_close `
  -p 5433:5432 postgres:17-alpine

# 2. Connection string and schema
$env:ConnectionStrings__Default = "Host=localhost;Port=5433;Database=nordic_hearth_close;Username=postgres;Password=$env:POSTGRES_PASSWORD"
dotnet tool restore
dotnet tool run dotnet-ef database update -p src/NordicHearthClose.Api -s src/NordicHearthClose.Api

# 3. Webhook secret (at least 32 characters; the API refuses to start otherwise)
$env:WEBHOOK_SECRET = -join ((1..32) | ForEach-Object { '{0:x2}' -f (Get-Random -Maximum 256) })

# 4. Start the API on http://localhost:5014 (Swagger UI: /swagger)
dotnet run --project src/NordicHearthClose.Api --launch-profile http
```

In a second PowerShell window, set the same `WEBHOOK_SECRET`, then:

```powershell
# 5. Send one signed demo webhook (expects HTTP 201)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/send-test-webhook.ps1

# 6. List today's transactions (business date in Europe/Oslo)
$oslo = [TimeZoneInfo]::FindSystemTimeZoneById('Central European Standard Time')
$date = [TimeZoneInfo]::ConvertTime([DateTimeOffset]::UtcNow, $oslo).ToString('yyyy-MM-dd')
Invoke-RestMethod "http://localhost:5014/api/transactions?businessDate=$date" | ConvertTo-Json -Depth 6

# 7. Close the day and read the Z report (201 first time, 200 with the same report after)
Invoke-WebRequest "http://localhost:5014/api/business-days/$date/close" -Method Post -UseBasicParsing | Select-Object StatusCode, Content
Invoke-RestMethod "http://localhost:5014/api/business-days/$date/z-report" | ConvertTo-Json -Depth 6

# 8. Closing status: last close, last and next automatic close, unreported transactions
Invoke-RestMethod "http://localhost:5014/api/business-days/status" | ConvertTo-Json -Depth 4

# 9. Download the closed day as SAF-T Cash Register XML (unsigned demo, not for submission)
Invoke-WebRequest "http://localhost:5014/api/saf-t/cash-register?from=$date&to=$date" -UseBasicParsing -OutFile "$env:TEMP\saf-t-demo.xml"
```

`send-test-webhook.ps1 -OrderType dine_in` sends a dine-in order instead of takeaway.

Re-running the script with `-EventId <event_id from step 5>` and `-PaymentId <payment_id from step 5>`
reuses the same IDs, but the script builds a new body (new timestamp and order number),
so the API answers `409 event_payload_mismatch`. Only a byte-for-byte identical
redelivery gets `200 duplicate_ignored`.

Clean up: `docker rm -f nordic-hearth-close-postgres`.

The first request after `dotnet run` can take a few seconds (JIT compilation, first
database connection).

## Tests

```powershell
dotnet build
dotnet test   # needs Docker: Testcontainers starts postgres:17-alpine
dotnet test --filter "Category!=Container"   # without building and running the Docker image
```

The SAF-T schema tests download the official XSD once (see "SAF-T export") and cache it under
`bin/`. Without network access and without a cached copy they fail with a message saying so.

## Webhook contract (summary)

`POST /webhooks/nordic-hearth/payments` with headers `X-NH-Timestamp` (unix seconds)
and `X-NH-Signature: sha256=<hex HMAC-SHA256(secret, timestamp + "." + raw body)>`.
Amounts are integers in øre.

| Outcome | Status | Body |
|---|---|---|
| New event | 201 | `{"status":"recorded","transaction_id":"..."}` |
| Same `event_id`, identical body | 200 | `{"status":"duplicate_ignored"}` |
| Same `event_id`, different body | 409 | `error_code: event_payload_mismatch` |
| New `event_id`, `payment_id` already recorded | 409 | `error_code: payment_already_recorded` |
| Any signature, header or timestamp problem | 401 | `error_code: invalid_signature` |
| Contract validation failure | 422 | stable `error_code`, e.g. `order_total_mismatch` |

Retries must resend a byte-identical body; any byte difference with the same event_id
returns 409 event_payload_mismatch.

`category` and `name` must not contain characters that XML 1.0 cannot carry, or control
characters other than tab, line feed and carriage return: `422 invalid_characters`.

## VAT

Simplified demo rules, not tax advice.

- Prices in the webhook are gross (VAT included), integers in øre.
- Rate by order type: `dine_in` 2500 bps (25 %), `takeaway` 1500 bps (15 %).
- Categories listed in `Vat:StandardRateCategories` (for example alcohol) always get
  `Vat:StandardRateBps` (2500), whatever the order type. The list is empty by default:
  the Nordic Hearth menu only has non-alcoholic drinks. Matching ignores case.
- All rates live in the `Vat` configuration section (`appsettings.json`, overridable with
  environment variables such as `Vat__StandardRateCategories__0=Alcohol`). The API refuses
  to start when a rate is missing or outside 0–10000.
- Per line: `vat = round(line_total * bps / (10000 + bps))`, integer arithmetic,
  half away from zero; `net = line_total - vat`. Lines are rounded first, totals are sums
  of rounded lines. The rate, VAT and net are stored on every line when the webhook is
  accepted and never recalculated.
- Lines stored before VAT existed were backfilled by the migration with the default
  rule (dine_in 2500, takeaway 1500, no category exceptions).

## Z report (closing a business day)

Simplified demo rules, not tax advice.

- `POST /api/business-days/{date}/close` closes one Europe/Oslo business date
  (`YYYY-MM-DD`): `201` the first time, `200` with the byte-identical report on every
  later call. An empty day can be closed (zero report). Today may be closed; a date after
  today in Oslo returns `422 business_date_in_future`, a malformed date `400`.
- Closes only move forward. Closing an open day on or before the last closed day returns
  `409 day_before_last_close` with `last_closed_business_date` (an already closed day
  still answers `200` with its report). If a day after the last close and before D has
  transactions without a report, closing D returns `409 previous_day_not_closed` with the
  earliest such `business_date`. Days without transactions never block and may be skipped.
- A transaction is **late** when its `business_date` is on or before the last closed day
  at the moment it is stored (`received_after_close = true`). That includes a skipped
  empty day that later receives a transaction.
- A report for D includes D's transactions **and** every earlier transaction that is not
  in a report yet (all of them late). Every included transaction gets `z_report_number`
  (shown by `GET /api/transactions`), so each transaction ends up in exactly one report.
- Response of `POST close` and `GET /api/business-days/{date}/z-report`:

  ```json
  { "report": { ...immutable snapshot... }, "pending_late": { "count": 1, "gross": 27700 } }
  ```

  `report` is returned byte for byte as stored (PostgreSQL `json`, not `jsonb`).
  `pending_late` is live: transactions of this day that arrived after its close and wait
  for the next report. `GET` returns `404 business_day_not_closed` for an open day.
- Snapshot contents: `schema_version` (first field, currently `1`), `business_date`,
  `report_number`, `closed_at`, `currency`,
  `transaction_count`, `gross_total`, `net_total`, `vat_total`, breakdowns per VAT rate
  (`gross`, `net`, `vat`), per category (`quantity`, `gross`), per order type and per
  payment provider (`count`, `gross`), and `late_from_earlier_dates`
  (`count`, `gross`, `business_dates`). All totals and breakdowns cover everything the
  report includes, late transactions too.
- Invariant, checked in code before saving: gross by VAT rate = `gross_total` = gross by
  category = gross by order type = gross by payment provider.
- Report numbers are a gap-free sequence starting at 1; `business_date` and
  `report_number` are unique and `report_number` is the foreign-key target of
  `sales_transactions.z_report_number`. A database trigger rejects every UPDATE and
  DELETE on `business_day_closes`.
- Concurrency: webhook inserts take a shared PostgreSQL advisory lock and a close takes
  it exclusively, so each transaction is committed either before a close (included, or
  it blocks the close as an unclosed earlier day) or after it (late, picked up by the
  next close). The exclusive hold also serializes report numbering.
- `closed_by` (`manual` or `auto`) records who closed the day. It is a column next to the
  report, not part of the snapshot, so a report reads the same however it was closed.
- Closing has no authentication, so the endpoint can be switched off with
  `Api:PublicCloseEndpointEnabled`; it is off in Production (see "Deployment").

## Automatic close

A background service closes finished business days by itself, every night at
`Closing:AutoCloseLocalTime` (default `03:00`, Europe/Oslo). Set
`Closing:AutoCloseEnabled` to `false` to close only by hand. Both settings are checked at
startup; the app refuses to start with an invalid time.

- One run closes, in date order, every day after the last closed day up to and including
  yesterday (Oslo) that has transactions without a Z report. Days without sales are
  skipped, so no zero reports are produced. Today is never closed.
- It uses the same closing code and the same lock as `POST .../close`, and stores
  `closed_by = 'auto'`. If someone closed the day by hand a moment earlier, the run finds
  nothing left to do.
- If a run fails, the error is logged with the business date, the remaining days wait,
  and the next run tries again. The service and the API keep running.
- The next run is computed from the Oslo wall clock, so it stays at 03:00 local time
  across daylight saving changes. A time that does not exist on the spring-forward night
  (for example 02:30) runs at 03:00 instead; a time that occurs twice on the fall-back night
  runs once, at its first occurrence.
- `GET /api/business-days/status` returns `last_closed_business_date`, `last_auto_close`
  (`at` and the `business_dates` it closed, or `null` before the first run since startup),
  `next_auto_close_at` (`null` when disabled) and `unreported` (`count`, `gross`,
  `earliest_business_date`) over every transaction not yet in a Z report, from any day.

**Sleep on free hosting and catch-up.** Free hosting tiers put an idle app to sleep and
wake it on the next request, so the process may simply not exist at 03:00. A missed timer
is never replayed. Instead, every application start begins with a catch-up run: it closes
every overdue day at once, oldest first, before waiting for the next 03:00. A restaurant
whose demo slept through three nights gets three reports, in date order, on the first
request after it wakes up. Until then the days stay open and `unreported` shows what is
waiting. The service is a convenience on top of manual closing, not a guarantee of
closing on time.

## SAF-T export

`GET /api/saf-t/cash-register?from=YYYY-MM-DD&to=YYYY-MM-DD` downloads closed days in the
Norwegian SAF-T Cash Register 1.00 format. The tests validate the generated files against the
official XSD.

**This is a demo file, not a filing.** It must not be submitted to any authority.

- Nothing is signed. `signature` is empty and `keyVersion` is `DEMO-UNSIGNED` on every
  transaction. The XSD requires both elements but accepts an empty signature. A real
  file carries signatures; no signature chain is generated here, so nothing looks signed.
- `headerComment` says so in the file: "Unsigned portfolio demo. Fictitious company. Not a
  cash register system. Not for submission."
- The company (`999999999`, "Nordic Hearth (DEMO, fictitious)"), its address and the register
  `NHC-DEMO-1` are fictitious. These constants live in one class, `SafTDemoProfile`, and
  cannot be changed by configuration.
- Passing the XSD only means the structure is right. It is not an approval.

**What a file contains**

- The Z reports whose `business_date` is in the range, and exactly the transactions with
  their `z_report_number`. A late transaction is therefore in the file once, with the report
  that included it, and its `transDate` can be earlier than `startDate`. Sales not yet in a
  Z report are not exported.
- `400` for a malformed date, `from` after `to`, more than 31 days (both ends count), or
  `from` and `to` in different years (`range_crosses_fiscal_year`);
  `422 no_closed_days_in_range` when no day in the range is closed.
- Before writing, every report is recomputed from its transactions and compared with the
  stored snapshot. Any difference, a code that cannot be mapped, or stored text with
  characters the webhook now rejects gives `500 export_inconsistent` and no file; the log
  has the details.

**Codes**

| Data | Code in the file | Official code |
|---|---|---|
| VAT 15 % | `vatCode` 15 | standard VAT code 31 |
| VAT 25 % | `vatCode` 25 | standard VAT code 3 |
| Starters, Main Courses, Burgers, Desserts | `AG-<category>` | 04006 Food |
| Drinks | `AG-Drinks` | 04011 Soft drinks/Mineral water |
| Any other category | `AG-<category>` | 04999 Other |
| Sale line | `SAL` | none published |
| Sale | `CASHSAL` | 11001 Cash sale |
| Provider `demo` | `DEMO` | 12999 Other |
| Provider `stripe_test` | `STRIPETEST` | 12003 Credit card |
| Z report | `ZREP` | 13009 Z report |

Category codes come from `SafT:ArticleGroupCodes` in `appsettings.json`. Categories whose
ID would not fit in 35 characters get a hash instead of the name; the name stays in `basicDesc`.

The XSD declares keys and references for these codes, but its selectors leave out the
namespace and match nothing, so a file with an undefined code still validates.
`SafTCodeValidator` checks them instead, on every export and in the tests.

**Interpretations.** The format documentation is not in the schema repository, so these are
readings of the XSD and the official example file, not confirmed rules:

- `reportGrandTotalSales` is the accumulated gross of all Z reports up to and including this
  one, also those before the range. There are no returns, so `reportGrandTotalReturn` is 0.00
  and `reportGrandTotalSalesNet` equals sales.
- `reportReceiptNum` is 0: this service prints no receipts.
- `artGroupNum` and `paymentNum` count transactions, not pieces or lines.
- `cashSaleAmnt` per VAT rate is the amount without VAT. Article group and payment amounts
  include VAT, and so does the unit price `ppu`.
- Counters for functions that do not exist here (cash drawer, copies, returns, discounts,
  voids, training) are 0. Breakdowns that need at least one row get a "None" row with zeros.
  A Z report without sales gets zero rows, with the article group `NOSALES`.
- `nr` and `transID` are both the public order number, and `desc` names the Z report, because
  the format has no field for that link. `eventText` of a Z report names its business date,
  which can be earlier than the event date.
- `fiscalYear` is the calendar year of the range, which cannot cross into another year.
  Dates and times are Europe/Oslo wall clock.
- The file name follows the official example: `SAF-T Cash Register_<company>_<yyyyMMddHHmmss>.xml`.

**Schema source.** The XSD is not in this repository, because
[Skatteetaten/saf-t](https://github.com/Skatteetaten/saf-t) has no license that allows
copying it. The tests and the public demo download it from a pinned commit and accept only this
exact file:

- `Norwegian_SAF-T_Cash_Register_Schema_v_1.00.xsd`
- commit `24088a0ce3d9359c4117aed5eefbdc590bec07d9`
- SHA-256 `b89e2f153d4b1665de02923f6cd4b757cf681a3c77b5427f386328ead7893837`

## Public demo

`/api/demo/*` lets a visitor run the whole flow without a secret or any input. It exists only
when `Demo:Enabled` is `true`, which is the case in Production. **Turning it on deletes data:**
the first start, and every reset after it, empties all three tables. To try it locally, use a
throwaway database and set `$env:Demo__Enabled = 'true'`.

| Endpoint | What it does |
|---|---|
| `POST /api/demo/send-order` | Makes a random order from a fixed copy of the Nordic Hearth menu, signs it and sends it |
| `POST /api/demo/resend` | Sends the last order again, the same bytes with a new signature: `duplicate_ignored` |
| `POST /api/demo/send-bad-signature` | Sends an order signed with a wrong key: `401`, nothing stored |
| `POST /api/demo/close-today` | Closes today in Oslo, and first any earlier day still open |
| `GET /api/demo/export` | `file_name`, `xsd_validation` and `xml` of this instance's closed days |
| `GET /api/demo/status` | Last and next reset, orders since the reset and their limit, Z reports, XSD state |

- **The same code as the webhook.** Orders go through `PaymentWebhookProcessor`, the class behind
  the webhook endpoint: signature check, validation and storage. The call happens inside the
  process, not over HTTP.
- **The webhook's answer is wrapped.** The three send actions return `200` with `webhook_status`
  and `webhook_body`, because a `401` is an expected result here. `close-today` returns
  `close_status` (201 or 200), `close_body` and `next_reset_at` in the same way.
- **When the demo itself refuses, it answers `409`** with an `error_code`: `send_order_first`
  (the last order is kept in memory, so it is gone after a restart or a reset) or
  `demo_capacity_reached`.
- **Limit: 100 orders per instance**, counted under a lock. The sample days do not count. The
  signed webhook itself has no such limit, but its orders do count.
- The export covers up to 31 days within one calendar year, so in the first days of January the
  December days are left out.

**Reset.** Z reports are immutable within one demo instance; the instance is recreated nightly
and 15 minutes after a demo close. A reset empties the sales, their lines and the Z reports, so
numbering starts again at 1, and adds three closed sample days (Z reports 1 to 3, the three days
before today). All of it is one transaction under the exclusive closing lock.

- Times: 04:00 in Oslo, one hour after the automatic close, or 15 minutes after the first manual
  close since the last reset, whichever comes first.
- A sleeping process misses the time. A reset that is due therefore also runs at startup and
  before any demo request is answered, so no demo answer comes from an expired instance.
- The trigger that rejects changes to Z reports stays as it is. `TRUNCATE` does not fire it, and
  only the function `reset_demo_instance`, owned by `nhc_migrator`, may truncate.

**XSD validation.** After startup the API downloads the official XSD in the background (pinned
commit and SHA-256, 10 second timeout, a new attempt every 5 minutes). The demo export is then
validated against the official XSD: `xsd_validation` is `valid`, `invalid`, or `unavailable`
while there is no schema. Everything else works without it. In `status` the field only says
whether the schema is loaded: `available` or `unavailable`.

## Request limits

Requests per minute, set in `RateLimits`. Above a limit the answer is `429` with
`error_code: rate_limit_exceeded` and a `Retry-After` header.

| Group | Per client | Everyone together |
|---|---|---|
| Demo `send-order`, `resend` and `send-bad-signature` | 10 | 60 |
| Demo `close-today` | 3 | 10 |
| Demo `export` and `GET /api/saf-t/cash-register` | 5 | 20 |
| Reads: demo `status`, transactions, Z reports, closing status, `/health` | 60 | 300 |

The signed webhook, `/health/live`, Swagger and the OpenAPI document have no limit.

**The client address is not trusted.** Render's documentation does not say how an application
learns it. The only source is
[a feedback thread](https://feedback.render.com/features/p/send-the-correct-xforwardedfor):
in 2021 Render staff wrote that the first `X-Forwarded-For` entry is the client, and a user later
reported that a value sent by the client is kept. The first entry is used, and anyone can forge
it. The per-client limits only keep ordinary visitors apart; the limits for everyone protect the
service. Someone who uses those up makes the others wait, for at most a minute at a time.

## Deployment

The API runs as a Docker web service on Render, the database on Neon. The repository holds
everything except the secrets and the steps below, which are done by hand.

| File | Purpose |
|---|---|
| `Dockerfile` | .NET 10 image, non-root, listens on `PORT` (Render's default is 10000) |
| `render.yaml` | Render Blueprint: service, domain, environment variables |
| `docs/neon/roles.sql` | Creates `nhc_migrator` (owns the schema) and `nhc_runtime` (the API) |
| `docs/neon/runtime-grants.sql` | Table privileges of `nhc_runtime` |
| `.github/workflows/migrate-neon.yml` | Applies migrations to Neon, started by hand |

### First deployment

Do the steps in this order. `<...>` marks values that belong only in Neon, GitHub or Render,
never in this repository.

1. **Neon, database.** In the project `nordic-hearth-close` (Frankfurt, branch `production`),
   make sure the database `nordic_hearth_close` exists and is owned by `neondb_owner`.
2. **Neon, roles.** Generate two different passwords (`openssl rand -hex 32`). Open the SQL
   Editor, select branch `production` and database `nordic_hearth_close`, paste
   `docs/neon/roles.sql`, replace both password placeholders and run it once. If the editor
   keeps a history, delete this entry, because it contains the passwords.
3. **GitHub, secret.** In the repository settings create the environment `production-neon`,
   allow only the branch `main` to deploy to it, and add the secret
   `NEON_MIGRATION_CONNECTION_STRING` with the **direct** address (host without `-pooler`):

   ```text
   Host=<endpoint>.<region>.aws.neon.tech;Database=nordic_hearth_close;Username=nhc_migrator;Password=<nhc_migrator password>;SSL Mode=VerifyFull;Channel Binding=Require
   ```

4. **GitHub, migrations.** Run the workflow "Migrate Neon production database" from `main` with
   the full SHA of the current `main` commit and the phrase `MIGRATE_NEON_PRODUCTION`. It stops
   unless the SHA is current and both CI jobs passed for it.
5. **Neon, privileges.** In the same SQL Editor and database, run `docs/neon/runtime-grants.sql`.
   The editor runs it as `neondb_owner`; it can be run any number of times.
6. **Render, Blueprint.** Create a Blueprint from this repository. When Render asks for
   `ConnectionStrings__Default`, enter the **pooled** address (host with `-pooler`):

   ```text
   Host=<endpoint>-pooler.<region>.aws.neon.tech;Database=nordic_hearth_close;Username=nhc_runtime;Password=<nhc_runtime password>;SSL Mode=VerifyFull;Channel Binding=Require;No Reset On Close=true;GSS Encryption Mode=Disable
   ```

   Render generates `WEBHOOK_SECRET` itself. Wait for the deploy, then open
   `https://<service>.onrender.com/health/live` and `/health`; both must answer `200`.
7. **DNS, CNAME.** At the DNS provider of `kamilsarbian.dev`, add a CNAME record `close` that
   points to the service's `<service>.onrender.com` host, shown in the Render dashboard.
8. **DNS, AAAA.** Remove any AAAA record for `close.kamilsarbian.dev`; Render uses IPv4 only.
9. **Render, domain.** The Blueprint already lists `close.kamilsarbian.dev`. Verify it under the
   service's custom domains, wait for the certificate and open
   `https://close.kamilsarbian.dev/health`.

### Later deployments

Deploys are manual (`autoDeployTrigger: off`). If a release contains migrations, run step 4
first, then step 5 if a migration added a table, a function or a column the API updates, then
deploy in the Render dashboard. Migrations must therefore work with the version that is still running.

### How it behaves

- **Missing migrations stop the start.** In Production the API reads `__EFMigrationsHistory`
  before anything else. If a migration is missing, or the history cannot be read, it logs an
  error that names the problem and exits. It never applies migrations itself.
- **A failed start exits with code 1.** Any startup error is caught and logged. Left unhandled,
  it would end in `abort()`, which as PID 1 in a container shows up as 139, a segmentation fault.
- **Two health endpoints.** `/health/live` only shows that the process answers; Render polls it,
  so health checks do not keep Neon awake. `/health` also checks the database.
- **No public close.** `Api:PublicCloseEndpointEnabled` is `false` in Production, so
  `POST /api/business-days/{date}/close` answers `404` and is not in the OpenAPI document. Days
  are closed by the automatic close, and today by the demo's `close-today`.
- **No SQL in the log.** Production logs EF Core commands from Warning up.
- **CORS.** Browsers may call the API with GET and POST from `https://www.kamilsarbian.dev`
  only (`Api:CorsOrigins`). Development also allows `http://localhost:5173` and `:5174`. CORS
  protects browsers, not the API: other clients can still call every public endpoint.

### Connection string and the Neon pooler

Neon's pooled address is PgBouncer in transaction mode: a server connection belongs to a client
only during a transaction.

| Parameter | Why |
|---|---|
| `No Reset On Close=true` | Required by Npgsql behind a transaction-mode pooler. Otherwise Npgsql sends `DISCARD ALL` when it reuses a connection |
| `SSL Mode=VerifyFull` | Encrypts and checks the certificate and host name. Neon's certificates are publicly trusted, so no certificate file is needed |
| `Channel Binding=Require` | Ties the password login to this TLS connection |
| `GSS Encryption Mode=Disable` | Optional. Npgsql 10 tries Kerberos encryption first, which Neon does not need and the image has no library for; without this setting the log shows a harmless `libgssapi_krb5` message |

Npgsql does not accept the `postgresql://` URL that Neon displays. Migrations use the direct
address, as Neon recommends.

The code is safe in transaction mode because it keeps nothing on a connection between
transactions. Its only advisory locks are `pg_advisory_xact_lock` (`BusinessDayCloser`) and
`pg_advisory_xact_lock_shared` (`SalesTransactionRecorder`), which end with their transaction.
There are no session-level locks, `SET`, `LISTEN` or temporary tables.

### Database roles

`nhc_runtime` can read and insert, and update a single column: `z_report_number`, assigned at
close. It cannot change or delete a sale or a Z report, truncate a table or change the schema.
Its one way to delete anything is `reset_demo_instance`, which empties the whole demo. The
function runs with its owner's rights (`SECURITY DEFINER`) and a fixed `search_path`.
`NeonRolesTests` runs both scripts as a non-superuser owner, like on Neon, and then records,
closes and exports as `nhc_runtime`. It also fails if a new table is missing from
`runtime-grants.sql`.

## Design decisions

- **Idempotency is decided by PostgreSQL.** `INSERT ... ON CONFLICT DO NOTHING` against the
  unique indexes on `event_id` and `payment_id`; the application never checks
  "does it exist?" before inserting.
- **Payload identity is the SHA-256 of the raw body bytes**, not of parsed JSON.
- **Payment providers:** `demo` and `stripe_test` are both accepted, matching Nordic Hearth.
- **Line `position` starts at 0**, matching Nordic Hearth's `order_items.position >= 0`.
- **Unparseable JSON** (including fractional amounts) returns `400 malformed_json`;
  `422` is reserved for contract validation of a well-formed body.
- **Swagger UI and OpenAPI** (`/swagger`, `/openapi/v1.json`) are exposed in every
  environment; this is a public portfolio demo.
- **One global closing lock.** Webhook inserts hold a shared PostgreSQL advisory lock and a
  day close holds it exclusively, so a close pauses incoming webhooks for a few
  milliseconds. In exchange the ordering rules (forward-only closes,
  `previous_day_not_closed`, late detection) hold under any concurrency.
- **Closes only move forward.** Z report numbers grow together with `business_date`,
  and every transaction lands in exactly one report: its own day's, or the next one if
  it arrived late.
- **Z report snapshots carry `schema_version`** (currently 1) as their first field, so
  stored reports stay readable if the shape changes later.
- **Automatic close catches up instead of trusting the timer.** A sleeping host misses
  timers, so the service works out from the database what is overdue, both at startup and
  at each nightly run. Time comes only from the injected `TimeProvider`, which lets tests
  run whole nights and both DST changes with a fake clock.
- **SAF-T export refuses rather than guesses.** A report that disagrees with its transactions,
  or a code without a mapping, stops the export; there is no partial or best-effort file.
- **The demo close needs no record of its own.** When the next reset is due follows from the last
  reset and the first manual Z report after it, so a crash cannot lose the 15-minute deadline.
- **Migrations never run at application startup.** Apply them explicitly with
  `dotnet-ef database update`; CI fails if the model has changes without a migration.
  In Production the API refuses to start while one is missing.
