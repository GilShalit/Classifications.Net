# Start API in background
$apiJob = Start-Job -ScriptBlock {
    Set-Location $using:PWD
    dotnet run --project Classifications.Net.Api
}

# Wait a moment for API to start
Start-Sleep -Seconds 3

# Start Blazor app in foreground
Write-Host "Starting Blazor app (Ctrl+C will stop both)..." -ForegroundColor Green
try {
    dotnet run --project Classifications.Net.Opus --launch-profile https
}
finally {
    # Clean up API when Blazor stops
    Write-Host "Stopping API..." -ForegroundColor Yellow
    Stop-Job -Job $apiJob
    Remove-Job -Job $apiJob
}