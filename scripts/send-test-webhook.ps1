<#
.SYNOPSIS
    Sends one signed payment.succeeded webhook to a locally running Nordic Hearth Close API.

.DESCRIPTION
    Demo only: fictitious order, simulated payment. The shared secret is read from the
    WEBHOOK_SECRET environment variable and is never written to disk or printed.
    Works in Windows PowerShell 5.1 and PowerShell 7+.

.EXAMPLE
    $env:WEBHOOK_SECRET = '<the same secret the API was started with>'
    ./scripts/send-test-webhook.ps1
    ./scripts/send-test-webhook.ps1 -BaseUrl http://localhost:5014 -EventId 3f1c... # resend an event
    ./scripts/send-test-webhook.ps1 -OrderType dine_in
    ./scripts/send-test-webhook.ps1 -SucceededAt (Get-Date).AddDays(-2) # a sale from an earlier day
#>
[CmdletBinding()]
param(
    [string] $BaseUrl = 'http://localhost:5014',
    [string] $EventId = [guid]::NewGuid().ToString(),
    [string] $PaymentId = [guid]::NewGuid().ToString(),
    [ValidateSet('takeaway', 'dine_in')]
    [string] $OrderType = 'takeaway',
    # When the payment succeeded (default: now). The signature timestamp is always now.
    [DateTimeOffset] $SucceededAt = [DateTimeOffset]::UtcNow
)

$ErrorActionPreference = 'Stop'

$secret = $env:WEBHOOK_SECRET
if ([string]::IsNullOrEmpty($secret) -or $secret.Length -lt 32) {
    throw 'Set $env:WEBHOOK_SECRET (at least 32 characters) to the secret the API uses.'
}

# Same alphabet as Nordic Hearth public order numbers: ROA- + 12 characters.
$alphabet = '23456789ABCDEFGHJKLMNPQRSTUVWXYZ'
$suffix = -join (1..12 | ForEach-Object { $alphabet[(Get-Random -Maximum $alphabet.Length)] })
$succeededAtText = $SucceededAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", [Globalization.CultureInfo]::InvariantCulture)

# Amounts are integers in øre: 2 x 109.00 NOK + 1 x 59.00 NOK = 277.00 NOK.
$payload = [ordered]@{
    event_id    = $EventId
    event_type  = 'payment.succeeded'
    occurred_at = $succeededAtText
    order       = [ordered]@{
        public_order_number = "ROA-$suffix"
        order_type          = $OrderType
        currency            = 'NOK'
        total_amount        = [long]27700
        lines               = @(
            [ordered]@{ position = 1; category = 'Burgers'; name = 'Fjord Burger'; quantity = 2; unit_price_amount = [long]10900; line_total_amount = [long]21800 },
            [ordered]@{ position = 2; category = 'Drinks'; name = 'Sparkling Water'; quantity = 1; unit_price_amount = [long]5900; line_total_amount = [long]5900 }
        )
    }
    payment     = [ordered]@{
        payment_id   = $PaymentId
        provider     = 'demo'
        amount       = [long]27700
        succeeded_at = $succeededAtText
    }
}

# Sign exactly the bytes that are sent: HMAC-SHA256(secret, timestamp + "." + body).
$body = $payload | ConvertTo-Json -Depth 6 -Compress
$bodyBytes = [Text.Encoding]::UTF8.GetBytes($body)
$timestamp = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds().ToString([Globalization.CultureInfo]::InvariantCulture)

$hmac = New-Object System.Security.Cryptography.HMACSHA256 (, [Text.Encoding]::UTF8.GetBytes($secret))
try {
    $prefix = [Text.Encoding]::ASCII.GetBytes("$timestamp.")
    $signed = New-Object byte[] ($prefix.Length + $bodyBytes.Length)
    [Array]::Copy($prefix, 0, $signed, 0, $prefix.Length)
    [Array]::Copy($bodyBytes, 0, $signed, $prefix.Length, $bodyBytes.Length)
    $signature = 'sha256=' + (-join ($hmac.ComputeHash($signed) | ForEach-Object { $_.ToString('x2') }))
}
finally {
    $hmac.Dispose()
}

$headers = @{ 'X-NH-Timestamp' = $timestamp; 'X-NH-Signature' = $signature }
$uri = "$($BaseUrl.TrimEnd('/'))/webhooks/nordic-hearth/payments"

Write-Host "POST $uri"
Write-Host "event_id=$EventId payment_id=$PaymentId succeeded_at=$succeededAtText"
try {
    $response = Invoke-WebRequest -Uri $uri -Method Post -Headers $headers -Body $bodyBytes `
        -ContentType 'application/json' -UseBasicParsing
    Write-Host "HTTP $([int]$response.StatusCode)"
    Write-Host $response.Content
}
catch [System.Net.WebException] {
    $errorResponse = $_.Exception.Response
    if ($null -eq $errorResponse) { throw }
    $reader = New-Object System.IO.StreamReader ($errorResponse.GetResponseStream())
    Write-Host "HTTP $([int]$errorResponse.StatusCode)"
    Write-Host $reader.ReadToEnd()
    exit 1
}
catch {
    # PowerShell 7 raises HttpResponseException instead of WebException.
    if ($null -ne $_.Exception.Response) {
        Write-Host "HTTP $([int]$_.Exception.Response.StatusCode)"
        Write-Host $_.ErrorDetails.Message
        exit 1
    }
    throw
}
