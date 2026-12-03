@echo off
setlocal
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo ERROR: .NET 9 SDK not found. Install .NET 9 SDK and Windows Desktop workload.
  exit /b 1
)
dotnet publish ScenarioConverter.csproj -c Release -r win-x64 --self-contained false -o "%~dp0publish\win-x64"
if errorlevel 1 exit /b %errorlevel%
if not exist "%~dp0publish\win-x64\ScenarioConverter.exe" (
  echo ERROR: ScenarioConverter.exe was not produced.
  exit /b 2
)
if not exist "%~dp0publish\win-x64\Profiles\RESONANCE_Markdown.json" (
  echo ERROR: RESONANCE profile is missing from publish output.
  exit /b 3
)
echo.
echo Release publish completed: %~dp0publish\win-x64
exit /b 0
