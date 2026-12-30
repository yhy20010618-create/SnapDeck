param(
    [switch]$WithTests,
    [string]$OutExePath = ""
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$vendor = Join-Path $root 'vendor'
$src = Join-Path $root 'src'
$tests = Join-Path $root 'tests'
$dist = Join-Path $root 'dist'
$icoPath = Join-Path $root 'assets\app.ico'
$netDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wpfDir = Join-Path $netDir 'WPF'
$winMeta = 'C:\Windows\System32\WinMetadata'

if (-not (Test-Path $icoPath)) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\gen-icon.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'SnapDeck icon generation failed.' }
}
New-Item -ItemType Directory -Force -Path $dist | Out-Null

$outExe = if ([string]::IsNullOrWhiteSpace($OutExePath)) { Join-Path $dist 'SnapDeck.exe' } else { $OutExePath }
$outDir = Split-Path -Parent $outExe
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }

# Deflate-compress optional WebView2 runtime DLLs so production single-file exe stays ultra-compact (~500 KB smaller)
$resTmp = Join-Path $env:TEMP ("snapdeck_res_" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $resTmp | Out-Null

try {
    $embedNames = @('Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll')
    $resArgs = @()
    foreach ($n in $embedNames) {
        $srcBytes = [System.IO.File]::ReadAllBytes((Join-Path $vendor $n))
        $dstPath = Join-Path $resTmp ($n + '.deflate')
        $fs = [System.IO.File]::Create($dstPath)
        try {
            $ds = New-Object System.IO.Compression.DeflateStream($fs, [System.IO.Compression.CompressionLevel]::Optimal, $true)
            try { $ds.Write($srcBytes, 0, $srcBytes.Length) } finally { $ds.Dispose() }
        } finally { $fs.Dispose() }
        $resArgs += "/resource:$dstPath,$n.deflate"
    }

    $args = @(
        '/nologo'
        '/target:winexe'
        '/platform:x64'
        '/optimize+'
        '/utf8output'
        "/win32icon:$icoPath"
        "/resource:$root\assets\icon\256.png,SnapDeck.png"
        "/resource:$root\assets\isrg-root-x2.der,ISRGRootX2.der"
        "/out:$outExe"
        '/r:System.dll'
        '/r:System.Core.dll'
        '/r:System.Security.dll'
        '/r:System.Drawing.dll'
        '/r:System.IO.Compression.dll'
        '/r:System.IO.Compression.FileSystem.dll'
        '/r:System.Windows.Forms.dll'
        '/r:System.Web.Extensions.dll'
        "/r:$netDir\System.Runtime.dll"
        "/r:$netDir\System.Runtime.WindowsRuntime.dll"
        "/r:$netDir\System.Runtime.InteropServices.WindowsRuntime.dll"
        "/r:$wpfDir\WindowsBase.dll"
        "/r:$wpfDir\UIAutomationClient.dll"
        "/r:$wpfDir\UIAutomationTypes.dll"
        "/r:$winMeta\Windows.Foundation.winmd"
        "/r:$winMeta\Windows.Security.winmd"
        "/r:$winMeta\Windows.Globalization.winmd"
        "/r:$winMeta\Windows.Graphics.winmd"
        "/r:$winMeta\Windows.Media.winmd"
        "/r:$winMeta\Windows.Storage.winmd"
        "/r:$vendor\Microsoft.Web.WebView2.Core.dll"
        "/r:$vendor\Microsoft.Web.WebView2.WinForms.dll"
    ) + $resArgs

    if ($WithTests) {
        $args += '/define:SNAPDECK_TESTS'
    }

    $srcFiles = Get-ChildItem $src -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
    $args += $srcFiles

    if ($WithTests) {
        $testFiles = Get-ChildItem $tests -Filter '*.cs' -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object { $_.FullName }
        $args += $testFiles
    }

    Write-Output "Building SnapDeck v3.4.2 ($outExe, WithTests=$WithTests) ..."
    & $csc @args
    if ($LASTEXITCODE -ne 0) {
        throw "csc failed with exit code $LASTEXITCODE"
    }

    $fi = Get-Item $outExe
    Write-Output ("Build succeeded: {0} ({1:N0} KB / {2:N0} bytes)" -f $fi.FullName, ($fi.Length / 1KB), $fi.Length)
}
finally {
    Remove-Item $resTmp -Recurse -Force -ErrorAction SilentlyContinue
}
