# Checks the Staging server: /health, then a phone sign-in with the test code.
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$cfg = Get-Content (Join-Path $root 'artifacts\secrets\webdeploy-staging.json') -Raw | ConvertFrom-Json
$u = if ($env:STAGING_URL) { $env:STAGING_URL } else { $cfg.url }
function Call($method, $path, $body) {
    try {
        $r = Invoke-WebRequest -UseBasicParsing -Method $method -Uri "$u$path" -ContentType 'application/json' -TimeoutSec 90 -Body $(if ($body) { $body | ConvertTo-Json -Compress } else { $null })
        Write-Host "$method $path -> $($r.StatusCode) $($r.Content.Substring(0, [Math]::Min(300, $r.Content.Length)))"
    } catch {
        $resp = $_.Exception.Response
        $text = ''
        if ($resp) { $text = (New-Object IO.StreamReader($resp.GetResponseStream())).ReadToEnd() }
        Write-Host "$method $path -> ERROR $($_.Exception.Message) $($text.Substring(0, [Math]::Min(1500, $text.Length)))"
    }
}
Call 'GET' '/health' $null
Call 'POST' '/api/auth/otp/request' @{ phoneNumber = '770000003' }
Call 'POST' '/api/auth/otp/verify' @{ phoneNumber = '770000003'; code = '123456' }
Call 'GET' '/api/catalog/businesses' $null
