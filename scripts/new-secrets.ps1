# Prints two different random secrets (Jwt:Secret and Qr:Secret) for an appsettings.*.Local.json.
# Run it once per environment; never reuse secrets between Staging and Production.
function New-Secret {
    $bytes = New-Object byte[] 48
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    [Convert]::ToBase64String($bytes)
}
Write-Host "Jwt:Secret = $(New-Secret)"
Write-Host "Qr:Secret  = $(New-Secret)"
