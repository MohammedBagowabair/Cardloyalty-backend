# Ships the Flutter repo: full check, commit and push on the feature branch.
param()
Remove-Item Env:LIVE_API_URL -ErrorAction SilentlyContinue
$msg = Get-Content (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'artifacts\agent\flutter-ship-message.txt') -Raw
& 'C:\Users\user\source\loyalty\scripts\ship.ps1' -Branch 'feature/p11-api-client' -Message $msg.Trim()
exit $LASTEXITCODE
