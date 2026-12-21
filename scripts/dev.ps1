<#
.SYNOPSIS
  Everyday developer commands for CardLoyalty.Backend (Windows / PowerShell).

.EXAMPLE
  ./scripts/dev.ps1 setup                 # restore tools + packages, build, test
  ./scripts/dev.ps1 migration AddBranches # create a new EF Core migration
  ./scripts/dev.ps1 db                    # apply migrations to the dev database
  ./scripts/dev.ps1 run                   # run the API (Swagger at http://localhost:5080/swagger)
  ./scripts/dev.ps1 test
  ./scripts/dev.ps1 publish               # self-contained folder for MonsterASP / IIS
#>
param(
    [Parameter(Position = 0)][ValidateSet('setup', 'migration', 'db', 'run', 'test', 'publish')]
    [string]$Command = 'run',
    [Parameter(Position = 1)][string]$Name
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$infra = 'src/CardLoyalty.Infrastructure'
$api = 'src/CardLoyalty.Api'

function Ensure-EfTool {
    if (-not (dotnet tool list --global | Select-String 'dotnet-ef')) {
        dotnet tool install --global dotnet-ef
    }
}

switch ($Command) {
    'setup' {
        Ensure-EfTool
        dotnet restore CardLoyalty.slnx
        dotnet build CardLoyalty.slnx --no-restore
        dotnet test CardLoyalty.slnx --no-build
    }
    'migration' {
        if (-not $Name) { throw 'Usage: ./scripts/dev.ps1 migration <Name>' }
        Ensure-EfTool
        dotnet ef migrations add $Name --project $infra --startup-project $infra --output-dir Persistence/Migrations
    }
    'db' {
        Ensure-EfTool
        dotnet ef database update --project $infra --startup-project $infra
    }
    'run' {
        dotnet run --project $api --launch-profile http
    }
    'test' {
        dotnet test CardLoyalty.slnx
    }
    'publish' {
        dotnet publish $api -c Release -o ./publish/api
        Write-Host "Published to ./publish/api — copy appsettings.Production.Local.json next to it on the server." -ForegroundColor Green
    }
}
