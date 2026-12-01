@echo off
setlocal
cd /d "%~dp0"
dotnet publish "src\ProcessResourceMonitor\ProcessResourceMonitor.csproj" -c Release -r win-x64 --self-contained false -o "publish"
if errorlevel 1 (
  echo Publish failed.
  exit /b 1
)
echo Published to "%~dp0publish".
