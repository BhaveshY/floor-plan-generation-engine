@echo off
setlocal DisableDelayedExpansion
title Plan Studio by EBA
set "DOTNET_ROOT=%~dp0.agents\skills\plan-studio\runtime"
if not exist "%DOTNET_ROOT%\dotnet.exe" goto missing
if not exist "%~dp0studio\FloorPlanGeneration.Web.dll" goto missing
cd /d "%~dp0studio" || exit /b 1
echo Open http://127.0.0.1:5127 in your browser when the server is listening.
echo Keep this window open while working. Press Ctrl+C to stop.
"%DOTNET_ROOT%\dotnet.exe" FloorPlanGeneration.Web.dll --urls http://127.0.0.1:5127
if not errorlevel 1 exit /b 0
pause
exit /b 1

:missing
echo Extract the entire Windows ZIP and keep the Plan Studio folder together.
pause
exit /b 1
