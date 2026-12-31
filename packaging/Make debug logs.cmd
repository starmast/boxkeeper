@echo off
rem For when Boxkeeper does not start, or crashed. Puts its logs into one file, without names or addresses. Nothing is sent anywhere.
rem If you start Boxkeeper with --Data or --Backups, add the same to the end of the next line.
"%~dp0Boxkeeper.exe" --DebugLogs true
echo.
pause
