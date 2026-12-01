@echo off
setlocal
cd /d "%~dp0"
dotnet build "ProcessResourceMonitor.slnx" -c Debug
if errorlevel 1 (
  echo Build failed.
  exit /b 1
)
echo Build succeeded.
