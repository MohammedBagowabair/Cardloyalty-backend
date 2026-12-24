# Runs all tests on a LocalDB instance of their own, so other projects using MSSQLLocalDB are not disturbed.
$ErrorActionPreference = 'Continue'
sqllocaldb create CardLoyaltyTests | Out-Null
sqllocaldb start CardLoyaltyTests
$env:CARDLOYALTY_TEST_LOCALDB = 'CardLoyaltyTests'
Set-Location (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
dotnet test CardLoyalty.slnx -nologo
$code = $LASTEXITCODE
$env:CARDLOYALTY_TEST_LOCALDB = $null
exit $code
