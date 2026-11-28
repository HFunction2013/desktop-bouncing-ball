#requires -Version 5
# Build BouncingBall.exe with the .NET Framework compiler that ships with Windows.
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $csc)) { throw 'csc.exe (.NET Framework 4.x) not found.' }

& $csc /nologo /target:winexe /platform:anycpu /out:BouncingBall.exe /win32manifest:app.manifest `
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll BouncingBall.cs
if ($LASTEXITCODE -ne 0) { throw "build failed with exit code $LASTEXITCODE" }

Get-Item -LiteralPath .\BouncingBall.exe | Select-Object FullName, Length, LastWriteTime
