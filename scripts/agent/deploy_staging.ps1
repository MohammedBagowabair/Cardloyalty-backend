# Publishes the API as Staging and uploads it to MonsterASP with WebDeploy, then checks /health.
# Login details are read from artifacts\secrets\webdeploy-staging.json (git-ignored), never from the repo.
$ErrorActionPreference = 'Continue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location $root
$cfg = Get-Content 'artifacts\secrets\webdeploy-staging.json' -Raw | ConvertFrom-Json
if (-not (Test-Path 'src\CardLoyalty.Api\appsettings.Staging.Local.json')) { throw 'appsettings.Staging.Local.json is missing' }

$out = Join-Path $root 'artifacts\publish-staging'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish src\CardLoyalty.Api -c Release -o $out /p:EnvironmentName=Staging -nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Write-Host "Published files: $((Get-ChildItem $out -Recurse -File).Count)"
if (-not (Test-Path (Join-Path $out 'appsettings.Staging.Local.json'))) { throw 'Staging settings were not published' }
# Admin web app (built by build_admin_web) goes in wwwroot\admin.
$adminWeb = Join-Path $root 'artifacts\admin-web'
if (Test-Path (Join-Path $adminWeb 'index.html')) {
    New-Item -ItemType Directory -Force (Join-Path $out 'wwwroot') | Out-Null
    Copy-Item $adminWeb (Join-Path $out 'wwwroot\admin') -Recurse -Force
    Write-Host 'Admin web included at /admin/'
}

$service = "https://$($cfg.server):$($cfg.port)/msdeploy.axd?site=$($cfg.site)"
$msdeploy = @("$env:ProgramFiles\IIS\Microsoft Web Deploy V3\msdeploy.exe", "${env:ProgramFiles(x86)}\IIS\Microsoft Web Deploy V3\msdeploy.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($msdeploy) {
    Write-Host "Uploading with msdeploy.exe"
    & $msdeploy -verb:sync "-source:contentPath=$out" "-dest:contentPath=$($cfg.site),computerName=$service,userName=$($cfg.user),password=$($cfg.password),authType=Basic" -allowUntrusted -enableRule:AppOffline -enableRule:DoNotDeleteRule 2>&1 | Select-Object -Last 15
    if ($LASTEXITCODE -ne 0) { throw 'msdeploy failed.' }
} else {
    Write-Host "msdeploy.exe not found; uploading with dotnet publish (MSDeploy)"
    dotnet publish src\CardLoyalty.Api -c Release -nologo /p:EnvironmentName=Staging /p:WebPublishMethod=MSDeploy `
        "/p:MSDeployServiceURL=$service" "/p:DeployIisAppPath=$($cfg.site)" "/p:UserName=$($cfg.user)" "/p:Password=$($cfg.password)" `
        /p:AllowUntrustedCertificate=true /p:SkipExtraFilesOnServer=true /p:EnableMSDeployAppOffline=true /p:MSDeployPublishMethod=WMSVC /p:AuthType=Basic
    if ($LASTEXITCODE -ne 0) { throw 'WebDeploy publish failed.' }
}

foreach ($i in 1..6) {
    Start-Sleep -Seconds 10
    try {
        $h = Invoke-WebRequest -UseBasicParsing "$($cfg.url -replace '^https://','http://')/health" -TimeoutSec 60
        Write-Host "Health: $($h.StatusCode) $($h.Content)"
        if ($h.Content -match 'Healthy') { Write-Host 'DEPLOY_OK'; exit 0 }
    } catch { Write-Host "Health attempt $i failed: $($_.Exception.Message)" }
}
Write-Host 'DEPLOY_HEALTH_FAILED'
exit 1
