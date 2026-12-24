$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$cfg = Get-Content (Join-Path $root 'artifacts\secrets\webdeploy-staging.json') -Raw | ConvertFrom-Json
$u = $cfg.url -replace '^https://', 'http://'
foreach ($p in '/admin/', '/admin/index.html', '/admin/login', '/admin/dashboard', '/health') {
    try { $r = Invoke-WebRequest -UseBasicParsing "$u$p" -TimeoutSec 90; Write-Host "GET $p -> $($r.StatusCode) $($r.Headers['Content-Type']) base:$([regex]::Match($r.Content,'<base href=\"[^\"]*\"').Value)" }
    catch { Write-Host "GET $p -> ERROR $($_.Exception.Message)" }
}
$req = [Net.WebRequest]::Create("$u/admin"); $req.AllowAutoRedirect = $false
try { $resp = $req.GetResponse() } catch { $resp = $_.Exception.InnerException.Response }
Write-Host "GET /admin -> $([int]$resp.StatusCode) Location: $($resp.Headers['Location'])"
