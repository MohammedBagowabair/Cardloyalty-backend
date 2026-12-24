# Runs the Flutter repo's full check (C:\Users\user\source\loyalty\scripts\check.ps1).
Remove-Item Env:LIVE_API_URL -ErrorAction SilentlyContinue
& 'C:\Users\user\source\loyalty\scripts\check.ps1'
exit $LASTEXITCODE
