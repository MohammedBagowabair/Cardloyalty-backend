<#
Publishes the API to MonsterASP with WebDeploy and checks /health.
  ./scripts/deploy.ps1 -Environment Staging -Url https://staging-api.yourdomain.com
Needs src/CardLoyalty.Api/Properties/PublishProfiles/<Environment>.pubxml, downloaded from the
MonsterASP panel (site > Deploy > WebDeploy publish profile). The password is asked for here and
never saved. appsettings.<Environment>.Local.json must already be on the server.
#>
param(
    [Parameter(Mandatory = $true)][ValidateSet('Staging', 'Production')][string]$Environment,
    [Parameter(Mandatory = $true)][string]$Url
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$profilePath = "src/CardLoyalty.Api/Properties/PublishProfiles/$Environment.pubxml"
if (-not (Test-Path $profilePath)) { throw "Missing $profilePath (download it from the MonsterASP panel)." }

dotnet test CardLoyalty.slnx -c Release
if ($LASTEXITCODE -ne 0) { throw 'Tests failed; not deploying.' }

$secure = Read-Host "WebDeploy password for $Environment" -AsSecureString
$password = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))

dotnet publish src/CardLoyalty.Api -c Release /p:PublishProfile=$Environment /p:Password=$password /p:EnvironmentName=$Environment
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

Start-Sleep -Seconds 10
$health = Invoke-WebRequest -UseBasicParsing "$Url/health"
Write-Host "Health: $($health.StatusCode) $($health.Content)"
if ($health.Content -notmatch 'Healthy') { throw 'Health check failed after deploy.' }
Write-Host "Deployed to $Environment." -ForegroundColor Green
