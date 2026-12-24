# Builds the Flutter admin web app against the Staging server and puts it in artifacts\admin-web,
# which deploy_staging copies into the API's wwwroot\admin.
$ErrorActionPreference = 'Continue'
$backend = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$cfg = Get-Content (Join-Path $backend 'artifacts\secrets\webdeploy-staging.json') -Raw | ConvertFrom-Json
$apiUrl = $cfg.url -replace '^https://', 'http://'
Push-Location 'C:\Users\user\source\loyalty\apps\admin'
flutter build web --release --target lib/main_api.dart --base-href /admin/ "--dart-define=API_BASE_URL=$apiUrl" --no-tree-shake-icons
$code = $LASTEXITCODE
Pop-Location
if ($code -ne 0) { Write-Host 'ADMIN_WEB_FAILED'; exit 1 }
$out = Join-Path $backend 'artifacts\admin-web'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
Copy-Item 'C:\Users\user\source\loyalty\apps\admin\build\web' $out -Recurse
Write-Host "ADMIN_WEB_OK $((Get-ChildItem $out -Recurse -File).Count) files, API $apiUrl"
