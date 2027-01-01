@echo off
setlocal EnableExtensions DisableDelayedExpansion
cd /d "%~dp0.." || exit /b 1
if not exist "Source\Processing\Bridge.cpp" exit /b 2
if not exist "Build\Processing" mkdir "Build\Processing"
if not exist "Build\Temp" mkdir "Build\Temp"
set "TEMP=%CD%\Build\Temp"
set "TMP=%TEMP%"
set "VSCMD_SKIP_SENDTELEMETRY=1"
set "VSCMD_START_DIR=%CD%"
set "vsenv=%ProgramFiles(x86)%\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
if defined VCToolsInstallDir if /i "%VSCMD_ARG_TGT_ARCH%"=="x64" goto compile
if not exist "%vsenv%" (
  echo Use the x64 Native Tools Command Prompt from Visual Studio 2022.
  exit /b 3
)
call "%vsenv%" >nul
if errorlevel 1 exit /b 4
:compile
cd /d "%~dp0.." || exit /b 5
cl.exe /nologo /O2 /std:c++17 /EHsc /MT /W4 /WX /utf-8 /fp:precise /D_USE_MATH_DEFINES /DNDEBUG /external:W0 /external:I"Source\Processing\vendor" /external:anglebrackets /LD /Fo"Build\Processing\Bridge.obj" /Fe"Build\Processing\PaxTrack.Stretch.dll" "Source\Processing\Bridge.cpp" /link /INCREMENTAL:NO /Brepro /OPT:REF /OPT:ICF /IMPLIB:"Build\Processing\PaxTrack.Stretch.lib"
if errorlevel 1 exit /b 6
copy /y "Build\Processing\PaxTrack.Stretch.dll" "Build\PaxTrack.Stretch.dll" >nul
if errorlevel 1 exit /b 7
echo Built "%CD%\Build\PaxTrack.Stretch.dll"
exit /b 0
