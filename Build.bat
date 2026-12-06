@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "cuttrBuildNoPause=%CUTTR_NO_PAUSE%"
set "CUTTR_NO_PAUSE=1"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build-cuttr.ps1" %*
set "cuttrBuildResult=%errorlevel%"
popd
if not defined cuttrBuildNoPause pause
exit /b %cuttrBuildResult%
