#requires -Version 7
<#
  Build BouncingBall.exe as a Native AOT binary (no .NET runtime needed on the target machine).

  Requirements:
    * .NET SDK 8.0+
    * Visual Studio with the "Desktop development with C++" workload (MSVC linker + Windows SDK)
      -> only needed on the build machine, not on the machine that runs the ball.
#>
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

function Find-VsWhere {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe",
        "${env:ProgramFiles}\Microsoft Visual Studio\Installer\vswhere.exe"
    )
    foreach ($c in $candidates) { if (Test-Path -LiteralPath $c) { return $c } }
    return $null
}

# --- locate MSVC link.exe (ILC needs it) ---
$link = $null
$vswhere = Find-VsWhere
if ($vswhere) {
    $link = & $vswhere -latest -products * -find "VC\Tools\MSVC\**\bin\Hostx64\x64\link.exe" 2>$null | Select-Object -First 1
}
if (-not $link) {
    $link = Get-ChildItem "C:\Program Files\Microsoft Visual Studio","C:\Program Files (x86)\Microsoft Visual Studio" `
        -Recurse -Filter link.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match 'Hostx64\\x64' } | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $link) {
    throw 'MSVC linker (link.exe) not found. Install "Desktop development with C++" workload in Visual Studio.'
}

$msvcRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $link))   # ...\VC\Tools\MSVC\<ver>
$msvcVerDir = Split-Path -Parent $msvcRoot                                  # ...\VC\Tools\MSVC
$vcToolsInstallDir = Split-Path -Parent $msvcVerDir                          # ...\VC\Tools\
$env:VCToolsInstallDir = $vcToolsInstallDir
$env:PATH = (Split-Path -Parent $link) + ';' + $env:PATH

# --- locate Windows SDK ---
$sdkRoot = "${env:ProgramFiles(x86)}\Windows Kits\10"
if (-not (Test-Path -LiteralPath "$sdkRoot\Lib")) { throw 'Windows 10/11 SDK not found.' }
$sdkVer = Get-ChildItem -LiteralPath "$sdkRoot\Lib" -Directory | Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty Name
$env:WindowsSdkDir = $sdkRoot
$env:WindowsSDKVersion = "$sdkVer\"
if (Test-Path -LiteralPath "$sdkRoot\bin\$sdkVer\x64") {
    $env:PATH = "$sdkRoot\bin\$sdkVer\x64;" + $env:PATH
}

Write-Host "MSVC     : $link"
Write-Host "Win SDK  : $sdkRoot\$sdkVer"

# --- publish ---
dotnet publish -c Release -r win-x64 --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$outExe = Join-Path $PSScriptRoot 'bin\Release\net8.0-windows\win-x64\publish\BouncingBall.exe'
if (-not (Test-Path -LiteralPath $outExe)) { throw "publish output not found: $outExe" }
Copy-Item -LiteralPath $outExe -Destination (Join-Path $PSScriptRoot 'BouncingBall.exe') -Force

Get-Item -LiteralPath (Join-Path $PSScriptRoot 'BouncingBall.exe') |
    Select-Object FullName, Length, LastWriteTime
