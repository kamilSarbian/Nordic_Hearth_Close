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
```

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
  (`YYYY-MM-DD`): `201` with the Z report the first time, `200` with the identical
  report on every later call. An empty day can be closed (zero report). A date after
  today in Oslo returns `422 business_date_in_future`; a malformed date `400`.
- `GET /api/business-days/{date}/z-report` returns the stored report plus
  `late_transaction_count`, or `404 business_day_not_closed`.
- Report numbers are a gap-free sequence starting at 1. They are assigned inside the
  close transaction under `pg_advisory_xact_lock`, and `business_date` and
  `report_number` are both unique.
- The report is stored as an immutable JSON snapshot in `business_day_closes`; a
  database trigger rejects every UPDATE and DELETE.
- Contents: `business_date`, `report_number`, `closed_at`, `currency`,
  `transaction_count`, `gross_total`, `net_total`, `vat_total`, and breakdowns per VAT
  rate (`gross`, `net`, `vat`), per category (`quantity`, `gross`), per order type and
  per payment provider (`count`, `gross`).
- Invariant, checked in code before saving: gross by VAT rate = `gross_total` = gross by
  category = gross by order type = gross by payment provider.
- A webhook for an already closed day is still stored (`201`) with
  `received_after_close = true`. It never changes the snapshot; it only raises
  `late_transaction_count`. Webhook inserts take a shared per-day advisory lock and the
  close takes it exclusively, so every transaction is either in the report or late.
- Closing has no authentication yet (planned for the demo stage).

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
- **Migrations never run at application startup.** Apply them explicitly with
  `dotnet-ef database update`; CI fails if the model has changes without a migration.
