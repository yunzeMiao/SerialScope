param([string]$Destination = (Join-Path $PSScriptRoot 'test-data'))
$ErrorActionPreference='Stop'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath "$fx\csc.exe")) { $fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
New-Item -ItemType Directory -Path $Destination -Force | Out-Null
$dir=(Resolve-Path -LiteralPath $Destination).Path
Push-Location $PSScriptRoot
try {
    & "$fx\csc.exe" /nologo /utf8output /codepage:65001 "/out:$dir\checks.exe" /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll .\Capture.cs .\BytePreview.cs .\XyModem.cs .\ZModem.cs .\XyChecks.cs .\LogNaming.cs .\CommandLibrary.cs .\LogFile.cs .\Checks.cs
    if ($LASTEXITCODE -ne 0) {throw 'Build failed.'}
    & "$dir\checks.exe" $dir
    if ($LASTEXITCODE -ne 0) {throw 'Checks failed.'}
    . .\compiler.ps1
    $uiOpts = $opts | Where-Object { $_ -ne '/target:winexe' }
    Copy-TerminalDependencies $dir
    & "$fx\csc.exe" @uiOpts /target:exe /main:SerialScope.ConsoleWindow "/out:$dir\clickchecks.exe" @src .\QuickCommandChecks.cs .\FeatureChecks.cs
    if ($LASTEXITCODE -ne 0) {throw 'Click test build failed.'}
    & "$dir\clickchecks.exe" $dir
    if ($LASTEXITCODE -ne 0) {throw 'Click checks failed.'}
} finally { Pop-Location }
