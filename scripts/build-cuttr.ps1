[CmdletBinding()]
param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$build = if ($env:CUTTR_BUILD_DIR) {
    [IO.Path]::GetFullPath($env:CUTTR_BUILD_DIR)
} else {
    [IO.Path]::GetFullPath((Join-Path $repo '..\build'))
}

try {
    New-Item -ItemType Directory -Force -Path $build | Out-Null
    Push-Location $repo
    try {
        & dotnet build (Join-Path $repo 'Cuttr.sln') -c $Configuration --nologo
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }
    } finally {
        Pop-Location
    }
    $exe = Join-Path $build "dotnet\bin\Cuttr.App\$Configuration\net8.0-windows\Cuttr.App.exe"
    Write-Host "Built $exe"
} catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
    if (-not $env:CUTTR_NO_PAUSE) { Read-Host 'Press Enter to close' | Out-Null }
    exit 1
}
