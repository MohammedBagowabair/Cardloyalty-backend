# Local task runner for CardLoyalty.Backend: lets Claude build, test, migrate,
# run the API and commit on this PC. Start it with _runner.cmd and leave the
# window open (minimized is fine). It only runs the actions listed below,
# inside this repo. Tasks arrive as artifacts\agent\task.json.
$ErrorActionPreference = 'Continue'
Set-Location (Join-Path $PSScriptRoot '..')
$root = (Get-Location).Path
$dir = Join-Path $root 'artifacts\agent'
New-Item -ItemType Directory -Force $dir | Out-Null
$host.UI.RawUI.WindowTitle = 'CardLoyalty backend runner'
Write-Host 'CardLoyalty backend runner is waiting for tasks from Claude.' -ForegroundColor Green
Write-Host 'Keep this window open (you can minimize it). Close it to stop.'

$env:PATH = "$env:PATH;$env:USERPROFILE\.dotnet\tools"
$apiPidFile = Join-Path $dir 'api.pid'

function Stop-Api {
    if (Test-Path $apiPidFile) {
        $apiPid = Get-Content $apiPidFile
        Get-Process -Id $apiPid -ErrorAction SilentlyContinue | Stop-Process -Force
        Remove-Item $apiPidFile -Force
        Write-Host "Stopped API process $apiPid"
    }
    Get-Process -Name 'CardLoyalty.Api' -ErrorAction SilentlyContinue | Stop-Process -Force
}

while ($true) {
    $request = Join-Path $dir 'task.json'
    if (Test-Path $request) {
        try {
            $task = Get-Content $request -Raw -Encoding UTF8 | ConvertFrom-Json
        } catch {
            Start-Sleep -Seconds 2
            continue
        }
        Remove-Item $request -Force
        $id = $task.id
        $log = Join-Path $dir "log-$id.txt"
        Write-Host "`n=== Task $id : $($task.action) ===" -ForegroundColor Cyan
        $global:LASTEXITCODE = 0
        & {
            switch ($task.action) {
                'verify' {
                    dotnet build CardLoyalty.slnx -nologo -v:q -clp:NoSummary
                    if ($LASTEXITCODE -eq 0) { dotnet test CardLoyalty.slnx --no-build -nologo }
                }
                'migration' {
                    if (-not (Get-Command dotnet-ef -ErrorAction SilentlyContinue)) { dotnet tool install --global dotnet-ef }
                    if (-not $task.name -or $task.name -notmatch '^[A-Za-z0-9]+$') { Write-Host 'Bad migration name'; $global:LASTEXITCODE = 2; return }
                    dotnet ef migrations add $task.name --project src\CardLoyalty.Infrastructure --startup-project src\CardLoyalty.Infrastructure --output-dir Persistence\Migrations
                }
                'drop_dev_db' {
                    # Development LocalDB only.
                    if (-not (Get-Command dotnet-ef -ErrorAction SilentlyContinue)) { dotnet tool install --global dotnet-ef }
                    Remove-Item Env:CARDLOYALTY_DB -ErrorAction SilentlyContinue
                    $env:CARDLOYALTY_DB = 'Server=(localdb)\MSSQLLocalDB;Database=CardLoyalty_Dev;Trusted_Connection=True;TrustServerCertificate=True'
                    dotnet ef database drop --force --project src\CardLoyalty.Infrastructure --startup-project src\CardLoyalty.Infrastructure
                }
                'env' {
                    dotnet --list-sdks
                    sqllocaldb info
                    sqllocaldb info MSSQLLocalDB
                    Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' } | Select-Object InterfaceAlias, IPAddress | Format-Table -AutoSize | Out-String
                }
                'start_api' {
                    Stop-Api
                    dotnet build src\CardLoyalty.Api -nologo -v:q -clp:NoSummary
                    if ($LASTEXITCODE -ne 0) { return }
                    $apiLog = Join-Path $dir 'api.log'
                    $p = Start-Process -FilePath 'dotnet' -ArgumentList 'run', '--no-build', '--project', 'src\CardLoyalty.Api', '--launch-profile', 'http' `
                        -WorkingDirectory $root -RedirectStandardOutput $apiLog -RedirectStandardError (Join-Path $dir 'api.err.log') -WindowStyle Hidden -PassThru
                    $p.Id | Set-Content $apiPidFile
                    Start-Sleep -Seconds 12
                    try { (Invoke-WebRequest -UseBasicParsing http://localhost:5080/health).Content } catch { "health check failed: $_" }
                }
                'stop_api' { Stop-Api }
                'firewall' {
                    # Lets phones on the same Wi-Fi reach the API on port 5080 (asks for admin rights once).
                    Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-Command', "New-NetFirewallRule -DisplayName 'CardLoyalty API 5080' -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Allow -Profile Private"
                }
                'commit' {
                    git add -A
                    git commit -m $task.message
                }
                'push' {
                    git push -u origin --all
                }
                'restart' {
                    # Starts a fresh runner (picking up changes to this file) and closes this one.
                    "exit=0 finished=$(Get-Date -Format o)" | Set-Content (Join-Path $dir "done-$id.txt")
                    Start-Process -FilePath (Join-Path $root '_runner.cmd') -WorkingDirectory $root
                    exit 0
                }
                default {
                    # Any other action runs scripts\agent\<action>.ps1 from this repo.
                    $script = Join-Path $root "scripts\agent\$($task.action).ps1"
                    if ($task.action -match '^[a-z_]+$' -and (Test-Path $script)) { & $script }
                    else { Write-Host "Unknown action: $($task.action)"; $global:LASTEXITCODE = 2 }
                }
            }
        } *>&1 | Tee-Object -FilePath $log
        $code = $LASTEXITCODE
        Set-Location $root
        "exit=$code finished=$(Get-Date -Format o)" | Set-Content (Join-Path $dir "done-$id.txt")
        Write-Host "=== Task $id finished (exit $code) ===" -ForegroundColor Cyan
    }
    Start-Sleep -Seconds 3
}
