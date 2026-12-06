$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$build = if ($env:CUTTR_BUILD_DIR) {
    [IO.Path]::GetFullPath($env:CUTTR_BUILD_DIR)
} else {
    [IO.Path]::GetFullPath((Join-Path $repo '..\build'))
}
$exe = Join-Path $build 'dotnet\bin\Cuttr.App\Release\net8.0-windows\Cuttr.App.exe'

try {
    if (-not (Test-Path -LiteralPath $exe)) {
        $env:CUTTR_NO_PAUSE = '1'
        & (Join-Path $PSScriptRoot 'build-cuttr.ps1') -Configuration Release
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $exe)) { throw 'Cuttr could not be built.' }
    }
    Start-Process -FilePath $exe -WorkingDirectory $repo
} catch {
    try {
        Add-Type -AssemblyName PresentationFramework
        [System.Windows.MessageBox]::Show($_.Exception.Message, 'Cuttr') | Out-Null
    } catch {
        Write-Host $_.Exception.Message -ForegroundColor Red
    }
    exit 1
}
