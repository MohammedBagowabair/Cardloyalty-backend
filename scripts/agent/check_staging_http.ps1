$env:STAGING_URL = 'http://loyalitycardapi.flyasp.net'
& (Join-Path $PSScriptRoot 'check_staging.ps1')
$env:STAGING_URL = $null
