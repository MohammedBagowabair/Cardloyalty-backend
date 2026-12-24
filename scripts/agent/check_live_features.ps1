# Live checks on Staging: admin web files are served, and a support request round trip works.
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$cfg = Get-Content (Join-Path $root 'artifacts\secrets\webdeploy-staging.json') -Raw | ConvertFrom-Json
$u = $cfg.url -replace '^https://', 'http://'
foreach ($p in '/admin', '/admin/', '/admin/main.dart.js', '/admin/flutter_bootstrap.js', '/admin/assets/AssetManifest.bin', '/admin/assets/FontManifest.json') {
    try {
        $r = Invoke-WebRequest -UseBasicParsing "$u$p" -TimeoutSec 90 -MaximumRedirection 0 -ErrorAction Stop
        Write-Host "GET $p -> $($r.StatusCode) $($r.Headers['Content-Type']) $($r.RawContentLength) bytes"
    } catch {
        $code = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 'ERR' }
        $loc = if ($_.Exception.Response) { $_.Exception.Response.Headers['Location'] } else { '' }
        Write-Host "GET $p -> $code $loc"
    }
}
function J($method, $path, $body, $token) {
    $h = @{}; if ($token) { $h.Authorization = "Bearer $token" }
    try {
        $r = Invoke-RestMethod -Method $method -Uri "$u$path" -Headers $h -ContentType 'application/json' -TimeoutSec 90 -Body $(if ($body) { $body | ConvertTo-Json -Compress } else { $null })
        return $r
    } catch {
        $resp = $_.Exception.Response; $t = ''
        if ($resp) { $t = (New-Object IO.StreamReader($resp.GetResponseStream())).ReadToEnd() }
        Write-Host "$method $path -> ERROR $t"; return $null
    }
}
J 'POST' '/api/auth/otp/request' @{ phoneNumber = '770000003' } $null | Out-Null
$cust = (J 'POST' '/api/auth/otp/verify' @{ phoneNumber = '770000003'; code = '123456' } $null).content.accessToken
$t = J 'POST' '/api/support/tickets' @{ subject = 'Live check'; message = 'Testing support on the live server' } $cust
Write-Host "open -> code $($t.code) id $($t.content.id) status $($t.content.status) role $($t.content.requesterRole)"
$admin = (J 'POST' '/api/auth/admin/login' @{ email = 'admin@cardloyalty.local'; password = 'Admin@12345' } $null).content.accessToken
$q = J 'GET' '/api/admin/support/tickets?status=open' $null $admin
Write-Host "admin queue -> code $($q.code) total $($q.content.total)"
$rep = J 'POST' "/api/admin/support/tickets/$($t.content.id)/replies" @{ body = 'Support works.' } $admin
Write-Host "reply -> code $($rep.code) status $($rep.content.status) messages $($rep.content.messages.Count)"
$res = J 'POST' "/api/admin/support/tickets/$($t.content.id)/status" @{ status = 'resolved' } $admin
Write-Host "resolve -> code $($res.code) status $($res.content.status)"
$mine = J 'GET' '/api/support/tickets' $null $cust
Write-Host "customer list -> code $($mine.code) count $($mine.content.Count)"
