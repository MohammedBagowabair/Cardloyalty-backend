# Read-only: why LocalDB does not start.
$d = Join-Path $env:LOCALAPPDATA 'Microsoft\Microsoft SQL Server Local DB\Instances\MSSQLLocalDB'
Get-Content (Join-Path $d 'error.log') -Tail 25 -ErrorAction SilentlyContinue
Write-Host '--- processes'
Get-Process sqlservr -ErrorAction SilentlyContinue | Select-Object Id, StartTime, Path | Format-List
Write-Host '--- disk / memory'
Get-PSDrive C, D | Select-Object Name, Free | Format-Table
$os = Get-CimInstance Win32_OperatingSystem; Write-Host "Free RAM MB: $([int]($os.FreePhysicalMemory/1024)) Free virtual MB: $([int]($os.FreeVirtualMemory/1024))"
