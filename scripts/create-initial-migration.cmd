@echo off
rem Creates the first EF Core migration (run once). Output goes to artifacts\migration.log
cd /d "%~dp0.."
if not exist artifacts mkdir artifacts
echo STARTED %date% %time% > artifacts\migration.log
dotnet tool list --global | findstr /i "dotnet-ef" >nul || dotnet tool install --global dotnet-ef >> artifacts\migration.log 2>&1
set PATH=%PATH%;%USERPROFILE%\.dotnet\tools
dotnet ef migrations add InitialCreate --project src\CardLoyalty.Infrastructure --startup-project src\CardLoyalty.Infrastructure --output-dir Persistence\Migrations >> artifacts\migration.log 2>&1
echo MIGRATION_EXIT=%ERRORLEVEL% >> artifacts\migration.log
dotnet build CardLoyalty.slnx -nologo -v:q -clp:NoSummary >> artifacts\migration.log 2>&1
echo BUILD_EXIT=%ERRORLEVEL% >> artifacts\migration.log
echo DONE >> artifacts\migration.log
