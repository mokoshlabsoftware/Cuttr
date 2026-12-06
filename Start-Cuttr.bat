@echo off
setlocal
pushd "%~dp0" || exit /b 1
if not defined CUTTR_BUILD_DIR set "CUTTR_BUILD_DIR=%~dp0..\build"
dotnet build "src\Cuttr.App\Cuttr.App.csproj" --configuration Release
if errorlevel 1 (
    pause
    exit /b 1
)
start "" "%CUTTR_BUILD_DIR%\dotnet\bin\Cuttr.App\Release\net8.0-windows\Cuttr.App.exe"
popd
