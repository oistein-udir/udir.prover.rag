$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$port = 8081
$baseUrl = "http://localhost:$port"

# Start the ingestion web app in the background (it keeps running so you can use the UI at $baseUrl).
$app = Start-Process dotnet -ArgumentList 'run', '--project', 'src/Udir.Chatbot.Ingestion', '--', '--urls', $baseUrl -WorkingDirectory $root -PassThru

# Wait until the app answers.
$ready = $false
for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
    Start-Sleep -Seconds 1
    try {
        Invoke-RestMethod -Uri "$baseUrl/api/jobs" -Method Get | Out-Null
        $ready = $true
    } catch { }
}
if (-not $ready) { throw "Ingestion app did not start at $baseUrl" }

# Queue a URL crawl job through the JSON API.
$body = @{
    urls        = @('https://www.udir.no/eksamen-og-prover/prover/nasjonale-prover/')
    allowedHost = 'udir.no'
} | ConvertTo-Json

Invoke-RestMethod -Uri "$baseUrl/api/jobs" -Method Post -ContentType 'application/json' -Body $body

Write-Host "Ingestion app running at $baseUrl (PID $($app.Id)). Jobs: $baseUrl/api/jobs"
