param(
    [Parameter(Mandatory = $true)]
    [ValidateRange(2023, 2100)]
    [int]$Year,

    [ValidateRange(0, 999999)]
    [int]$MeetingKey = 0
)

$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)

function Invoke-OpenF1Tool {
    param([string[]]$ToolArguments)

    & docker compose run --rm openf1-tools @ToolArguments
    if ($LASTEXITCODE -ne 0) {
        throw "OpenF1-Import fehlgeschlagen (Exitcode $LASTEXITCODE)."
    }
}

# The upstream scraper reads the published schedule directly from formula1.com.
Invoke-OpenF1Tool -ToolArguments @('-m', 'openf1.services.f1_scraping.schedule', 'ingest-meetings', '--year', "$Year")
Invoke-OpenF1Tool -ToolArguments @('-m', 'openf1.services.f1_scraping.schedule', 'ingest-sessions', '--year', "$Year")

if ($MeetingKey -eq 0) {
    Write-Host "Saison ${Year}: Rennkalender und Sessions importiert."
    exit 0
}

$sessions = @(Invoke-RestMethod -Uri "http://localhost:8000/v1/sessions?meeting_key=$MeetingKey" -TimeoutSec 30)
if ($sessions.Count -eq 0) {
    throw "Meeting $MeetingKey wurde in Saison $Year nicht gefunden."
}

$completed = $sessions | Where-Object {
    $_.year -eq $Year -and
    $_.session_name -in @('Qualifying', 'Sprint Qualifying', 'Sprint', 'Race') -and
    [datetime]$_.date_end -lt [datetime]::UtcNow
}
foreach ($session in $completed) {
    Write-Host "Importiere $($session.session_name) (Session $($session.session_key)) von formula1.com ..."
    Invoke-OpenF1Tool -ToolArguments @('-m', 'openf1.services.f1_scraping.session_result', '--meeting-key', "$MeetingKey", '--session-key', "$($session.session_key)")
}

Write-Host "Meeting ${MeetingKey}: $(@($completed).Count) veröffentlichte Ergebnislisten importiert."
