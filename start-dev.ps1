# Start API in a new visible terminal window
$repoRoot = $PSScriptRoot
$apiProject = Join-Path $repoRoot 'Classifications.Net.Api'
Start-Process powershell -ArgumentList "-NoExit", "-ExecutionPolicy", "Bypass", "-Command", "cd '$apiProject'; dotnet run" -WorkingDirectory $apiProject

# Wait a moment for API to start
Start-Sleep -Seconds 3

# Start Blazor app in foreground
Write-Host "Starting Blazor app (Ctrl+C will stop both)..." -ForegroundColor Green
dotnet run --project Classifications.Net.Client --launch-profile https