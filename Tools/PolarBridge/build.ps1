param([string]$Python = "python")
$ErrorActionPreference = "Stop"
$project = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$dest = Join-Path $project 'Assets\StreamingAssets\PolarBridge'
$stage = Join-Path ([IO.Path]::GetTempPath()) ("InFlowPolarBuild-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
& $Python -B -m unittest discover -s $PSScriptRoot -p "test_*.py"
if ($LASTEXITCODE) { throw "Bridge tests failed." }
& $Python -B -m PyInstaller --noconfirm --onefile --noupx --console --name InFlowPolar --log-level WARN --collect-submodules bleak.backends.winrt --collect-submodules winrt --distpath $stage --workpath (Join-Path $stage 'work') --specpath $stage (Join-Path $PSScriptRoot 'bridge.py')
if ($LASTEXITCODE) { throw "Polar bridge build failed." }
New-Item -ItemType Directory -Path $dest -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $stage 'InFlowPolar.exe') -Destination $dest -Force
Get-FileHash -LiteralPath (Join-Path $dest 'InFlowPolar.exe')
