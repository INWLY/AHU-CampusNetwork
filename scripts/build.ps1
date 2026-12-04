$ErrorActionPreference = 'Stop'

$scriptDir = $PSScriptRoot
$repoRoot  = Split-Path -Parent $scriptDir
$srcDir    = Join-Path $repoRoot 'src'
$distDir   = Join-Path $repoRoot 'dist'
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

$outExe   = Join-Path $distDir 'CampusNetwork.exe'
$srcFile  = Join-Path $srcDir 'CampusNetwork.cs'
$manifest = Join-Path $srcDir 'app.manifest'
$iconFile = Join-Path $distDir 'app.ico'

# 1. Generate multi-resolution app icon
& (Join-Path $scriptDir 'make-icon.ps1') -OutputPath $iconFile

# 2. Compile as standalone Windows GUI executable (/target:winexe -> zero console window)
$fwDir  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wpfDir = Join-Path $fwDir 'WPF'
$csc    = Join-Path $fwDir 'csc.exe'

$args = @(
    '/nologo'
    '/target:winexe'
    '/optimize+'
    '/debug-'
    '/filealign:512'
    '/utf8output'
    "/out:$outExe"
    "/win32manifest:$manifest"
    "/win32icon:$iconFile"
    "/r:$wpfDir\PresentationFramework.dll"
    "/r:$wpfDir\PresentationCore.dll"
    "/r:$wpfDir\WindowsBase.dll"
    "/r:$fwDir\System.Xaml.dll"
    "/r:$fwDir\System.Windows.Forms.dll"
    "/r:$fwDir\System.Drawing.dll"
    "/r:$fwDir\System.Security.dll"
    "/r:$fwDir\System.Xml.dll"
    $srcFile
)

& $csc @args
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe compilation failed with exit code $LASTEXITCODE"
}

Remove-Item -LiteralPath $iconFile -Force -ErrorAction SilentlyContinue
Write-Output "Built successfully: $outExe ($((Get-Item $outExe).Length) bytes)"
