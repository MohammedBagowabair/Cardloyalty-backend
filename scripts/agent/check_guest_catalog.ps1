# Live check on Staging: the public pages' data loads without signing in, private data does not.
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$cfg = Get-Content (Join-Path $root 'artifacts\secrets\webdeploy-staging.json') -Raw | ConvertFrom-Json
$u = $cfg.url -replace '^https://', 'http://'
$b = Invoke-RestMethod "$u/api/catalog/businesses" -TimeoutSec 90
Write-Host "businesses: $($b.content.total)"
foreach ($x in $b.content.items) {
    $p = Invoke-RestMethod "$u/api/catalog/businesses/$($x.id)/programs" -TimeoutSec 90
    Write-Host "  shop $($x.id) status $($x.status): $(@($p.content).Count) programs [$(@($p.content | ForEach-Object { $_.status }) -join ',')]"
}
try { Invoke-WebRequest -UseBasicParsing "$u/api/me/cards" -TimeoutSec 90 | Out-Null; Write-Host 'PRIVATE DATA OPEN' }
catch { Write-Host "my cards without sign-in -> $([int]$_.Exception.Response.StatusCode)" }
