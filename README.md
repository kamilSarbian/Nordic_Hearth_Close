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
```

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
