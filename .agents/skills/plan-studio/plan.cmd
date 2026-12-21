@echo off
setlocal DisableDelayedExpansion
if exist "%~dp0cli\FloorPlanGeneration.Cli.dll" goto portable
if exist "%~dp0engine\plan.cmd" goto installed
set "project=%~dp0..\..\..\FloorPlanGeneration.Cli"
if not exist "%project%\FloorPlanGeneration.Cli.csproj" goto bootstrap
set "sdk=%~dp0..\..\..\.dotnet\dotnet.exe"
if exist "%sdk%" goto build
where.exe dotnet.exe >nul 2>nul
if errorlevel 1 goto missing
set "sdk=dotnet.exe"

:build
"%sdk%" build "%project%" -c Release --nologo --verbosity quiet 1>&2
if errorlevel 1 exit /b 1
"%sdk%" "%project%\bin\Release\net8.0\FloorPlanGeneration.Cli.dll" %*
exit /b %errorlevel%

:portable
set "DOTNET_ROOT=%~dp0runtime"
if not exist "%DOTNET_ROOT%\dotnet.exe" goto missing
"%DOTNET_ROOT%\dotnet.exe" "%~dp0cli\FloorPlanGeneration.Cli.dll" %*
exit /b %errorlevel%

:bootstrap
if not exist "%~dp0install.ps1" goto missing
set "shell=powershell.exe"
where.exe pwsh.exe >nul 2>nul && set "shell=pwsh.exe"
"%shell%" -NoProfile -NonInteractive -File "%~dp0install.ps1" -Here 1>&2
if errorlevel 1 (
  echo For a verified portable install, see https://github.com/BhaveshY/floor-plan-generation-engine/blob/main/INSTALL.md#windows-with-restricted-script-execution 1>&2
  exit /b 1
)

:installed
"%~dp0engine\plan.cmd" %*

:missing
echo See INSTALL.md for the Windows package, or install the .NET 8 SDK to run from source. 1>&2
exit /b 1
