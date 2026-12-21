@echo off
setlocal DisableDelayedExpansion
if exist "%~dp0cli\FloorPlanGeneration.Cli.dll" goto portable
set "project=%~dp0..\..\..\FloorPlanGeneration.Cli"
set "sdk=%~dp0..\..\..\.dotnet\dotnet.exe"
if exist "%sdk%" goto build
where.exe dotnet.exe >nul 2>nul
if errorlevel 1 goto missing
set "sdk=dotnet.exe"

:build
if not exist "%project%\FloorPlanGeneration.Cli.csproj" goto missing
"%sdk%" build "%project%" -c Release --nologo --verbosity quiet 1>&2
if errorlevel 1 exit /b 1
"%sdk%" "%project%\bin\Release\net8.0\FloorPlanGeneration.Cli.dll" %*
exit /b %errorlevel%

:portable
set "DOTNET_ROOT=%~dp0runtime"
if not exist "%DOTNET_ROOT%\dotnet.exe" goto missing
"%DOTNET_ROOT%\dotnet.exe" "%~dp0cli\FloorPlanGeneration.Cli.dll" %*
exit /b %errorlevel%

:missing
echo Extract the complete Windows Plan Studio ZIP or install the .NET 8 SDK to run from source. 1>&2
exit /b 1
