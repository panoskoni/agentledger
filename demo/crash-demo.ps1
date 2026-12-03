<#
.SYNOPSIS
Runs the crash demo: the refund agent crashes right after it paid a refund, starts again, and
finishes the run without paying the refund a second time.

.DESCRIPTION
1. Starts the sample with Docker Compose.
2. Asks for a refund of 60 EUR for order-1002, the order the compose file makes crash.
3. Waits for the agent to crash after the payment API charged the refund, before the journal
   recorded the call.
4. Starts the agent again and waits for its resumer to finish the run: it checks the payment API
   instead of paying again.
5. Fails unless the run completed and the payment API holds exactly one charge for it.

The refund agent only accepts access tokens of Duende's demo IdentityServer, so the script signs in
there as a machine, with the client credentials of the public demo client, and calls the agent with
that token; the run belongs to that client.

The services keep running afterwards, so the run and its traces can be looked at; stop them with
"docker compose down".
#>
[CmdletBinding()]
param(
    [string] $AgentUrl = "http://127.0.0.1:8080",
    [string] $PaymentsUrl = "http://127.0.0.1:8081",

    # The public demo client of the Duende demo IdentityServer; Duende publishes this secret, it
    # protects nothing.
    [string] $Authority = "https://demo.duendesoftware.com",
    [string] $ClientId = "interactive.confidential",
    [string] $ClientSecret = "secret",

    # The lease of the crashed host must expire (30 seconds) and the resumer must look again
    # (every 10 seconds); 3 minutes leaves room for a slow machine.
    [int] $TimeoutSeconds = 180
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

function Wait-Until([string] $Description, [scriptblock] $Condition) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $lastError = "none"
    while ((Get-Date) -lt $deadline) {
        try {
            if (& $Condition) {
                return
            }
        }
        catch {
            # Not there yet, for example a host that is still starting; kept for the timeout message.
            $lastError = $_
        }

        Start-Sleep -Seconds 1
    }

    throw "Timed out after $TimeoutSeconds seconds waiting for $Description. Last error: $lastError"
}

# Throws when Docker cannot tell, so a failing docker command never reads as a crashed agent.
function Test-AgentRunning {
    $containerId = docker compose ps --all --quiet refund-agent
    if (-not $containerId) {
        throw "docker compose knows no refund-agent container."
    }

    $running = docker inspect --format "{{.State.Running}}" $containerId
    if ($LASTEXITCODE -ne 0) {
        throw "docker inspect failed for the refund-agent container."
    }

    return $running -eq "true"
}

Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    # The refund agent, what it needs and the dashboard for its traces; the demo does not use the
    # portal.
    Write-Host "Starting the sample..."
    docker compose up --detach --build --wait refund-agent dashboard
    if ($LASTEXITCODE -ne 0) {
        throw "docker compose up failed."
    }

    Wait-Until "the refund agent" { (Invoke-RestMethod "$AgentUrl/health").status -eq "Healthy" }
    Wait-Until "the payment API" { (Invoke-RestMethod "$PaymentsUrl/health").status -eq "Healthy" }

    $tokenRequest = @{ grant_type = "client_credentials"; client_id = $ClientId; client_secret = $ClientSecret; scope = "api" }
    $token = (Invoke-RestMethod -Method Post "$Authority/connect/token" -ContentType "application/x-www-form-urlencoded" -Body $tokenRequest).access_token
    $headers = @{ Authorization = "Bearer $token" }
    Write-Host "Signed in at $Authority as the client $ClientId."

    $request = @{ text = "Please refund 60 EUR for order-1002, the parcel arrived empty." } | ConvertTo-Json
    $runId = (Invoke-RestMethod -Method Post "$AgentUrl/refunds" -Headers $headers -ContentType "application/json" -Body $request).runId
    $idempotencyKey = "${runId}:pay-refund"
    Write-Host "Asked for a refund of order-1002; run $runId."

    Wait-Until "the refund agent to crash after the payment" { -not (Test-AgentRunning) }
    $charges = @((Invoke-RestMethod "$PaymentsUrl/charges?idempotencyKey=$idempotencyKey"))
    Write-Host "The refund agent crashed after the payment; the payment API holds $($charges.Count) charge for the run."

    Write-Host "Starting the refund agent again..."
    docker compose start refund-agent
    if ($LASTEXITCODE -ne 0) {
        throw "docker compose start failed."
    }

    # Waits until the run leaves Running, so a run that ends otherwise fails the demo at once, with
    # its status, instead of after the timeout.
    Wait-Until "run $runId to finish" { (Invoke-RestMethod "$AgentUrl/refunds/$runId" -Headers $headers).status -ne "Running" }
    $run = Invoke-RestMethod "$AgentUrl/refunds/$runId" -Headers $headers
    $charges = @((Invoke-RestMethod "$PaymentsUrl/charges?idempotencyKey=$idempotencyKey"))

    if ($run.status -ne "Completed" -or $run.result.outcome -ne "Refunded" -or $charges.Count -ne 1) {
        throw "The run ended as $($run.status) ($($run.error)) with $($charges.Count) charges; expected one refund paid once."
    }

    Write-Host "The run completed after the restart with charge $($run.result.chargeId), and the payment API holds exactly 1 charge for it: the refund was paid once."
    Write-Host "Traces: http://localhost:18888"
}
finally {
    Pop-Location
}
