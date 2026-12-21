@echo off
rem Restore, build and test the whole solution; output goes to artifacts\verify.log
cd /d "%~dp0.."
if not exist artifacts mkdir artifacts
echo STARTED %date% %time% > artifacts\verify.log
dotnet --list-sdks >> artifacts\verify.log 2>&1
dotnet restore CardLoyalty.slnx >> artifacts\verify.log 2>&1
echo RESTORE_EXIT=%ERRORLEVEL% >> artifacts\verify.log
dotnet build CardLoyalty.slnx --no-restore -nologo -v:q -clp:NoSummary >> artifacts\verify.log 2>&1
echo BUILD_EXIT=%ERRORLEVEL% >> artifacts\verify.log
dotnet test CardLoyalty.slnx --no-build -nologo >> artifacts\verify.log 2>&1
echo TEST_EXIT=%ERRORLEVEL% >> artifacts\verify.log
echo DONE >> artifacts\verify.log
