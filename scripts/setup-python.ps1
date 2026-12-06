$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$pythonPath = Join-Path $projectRoot '.venv\Scripts\python.exe'

function Invoke-Checked {
    param([string]$Command, [string[]]$Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Command failed with exit code $LASTEXITCODE"
    }
}

if (-not (Test-Path -LiteralPath $pythonPath)) {
    Invoke-Checked 'py' @('-3.13', '-m', 'venv', (Join-Path $projectRoot '.venv'))
}

Invoke-Checked $pythonPath @('-c', "import sys, struct; assert sys.version_info[:2] == (3, 13) and struct.calcsize('P') == 8, 'Cuttr requires 64-bit Python 3.13'")
Invoke-Checked $pythonPath @('-m', 'pip', 'install', 'pip==26.2.1')
# Official Windows CPython 3.13 wheels with explicit download endpoints.
# SHA-256 hashes are published in the official PyTorch CUDA 12.8 package index.
& $pythonPath -c "import importlib.metadata as m, sys; installed = {d.metadata['Name'].lower(): d.version for d in m.distributions()}; sys.exit(0 if installed.get('torch') == '2.10.0+cu128' and installed.get('torchvision') == '0.25.0+cu128' else 1)"
if ($LASTEXITCODE -ne 0) {
    Invoke-Checked $pythonPath @(
        '-m', 'pip', 'install', '--no-cache-dir',
        'https://download.pytorch.org/whl/cu128/torch-2.10.0%2Bcu128-cp313-cp313-win_amd64.whl#sha256=4d1b0b49c54223c7c04050b49eac141d77b6edbc34aea1dfc74a6fdb661baa8c',
        'https://download.pytorch.org/whl/cu128/torchvision-0.25.0%2Bcu128-cp313-cp313-win_amd64.whl#sha256=e2e0317e3861bba1b5aeba7c1cb4bcd50937cf0bffdbea478619d1f5f73e9050'
    )
}
$requirementsPath = Join-Path $projectRoot 'requirements.lock.txt'
if (-not (Test-Path -LiteralPath $requirementsPath)) {
    $requirementsPath = Join-Path $projectRoot 'requirements.txt'
}
Invoke-Checked $pythonPath @('-m', 'pip', 'install', '--no-cache-dir', '-r', $requirementsPath)
Invoke-Checked $pythonPath @('-m', 'pip', 'check')
Write-Host "Python environment ready: $pythonPath"
Write-Host 'Run scripts/check-sam3.py with this interpreter to verify local GPU inference.'
