param([string]$Destination = (Join-Path $PSScriptRoot 'bin'))
$ErrorActionPreference='Stop'
New-Item -ItemType Directory -Path $Destination -Force | Out-Null
$target = Join-Path (Resolve-Path -LiteralPath $Destination).Path 'SerialScope.exe'
Push-Location $PSScriptRoot
try {
    . .\compiler.ps1
    & "$fx\csc.exe" @opts "/out:$target" @src
    if ($LASTEXITCODE -ne 0) {throw 'Build failed.'}
    Copy-TerminalDependencies (Split-Path -Parent $target)
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.txt') -Destination (Join-Path (Split-Path -Parent $target) '使用说明.txt') -Force
    Get-Item -LiteralPath $target | Select-Object FullName,Length
} finally { Pop-Location }
