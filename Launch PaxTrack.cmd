@echo off
setlocal EnableExtensions DisableDelayedExpansion
cd /d "%~dp0" || exit /b 3
if not exist "%~dp0Release\PaxTrack.exe" goto incomplete
if not exist "%~dp0Release\PaxTrack.dll" goto incomplete
if not exist "%~dp0Release\PaxTrack.runtimeconfig.json" goto incomplete
if not exist "%~dp0Release\PaxTrack.deps.json" goto incomplete
if not exist "%~dp0Release\coreclr.dll" goto incomplete
if not exist "%~dp0Release\PresentationFramework.dll" goto incomplete
if not exist "%~dp0Release\PaxTrack.Stretch.dll" goto incomplete
if "%~1"=="" goto desk
if "%~1"=="--verify" goto verify
if "%~1"=="--verify-restart" goto verify
if "%~1"=="--verify-crash" goto verify
if "%~1"=="--verify-soak" goto verify
if "%~1"=="--verify-service" goto verify
if "%~1"=="--verify-service-quick" goto verify
if "%~1"=="--verify-views" goto verify
exit /b 64
:desk
start "" /D "%~dp0Release" "%~dp0Release\PaxTrack.exe"
exit /b %errorlevel%
:verify
"%~dp0Release\PaxTrack.exe" "%~1"
exit /b %errorlevel%
:incomplete
echo The PaxTrack package is incomplete. Extract the whole ZIP into a new writable folder.
if "%~1"=="" pause
exit /b 2
