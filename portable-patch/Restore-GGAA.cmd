@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0Apply-GGAA.ps1" -Restore %*
set "code=%ERRORLEVEL%"
pause
exit /b %code%
