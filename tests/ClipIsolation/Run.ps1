param(
    [string]$Source = (Join-Path $PSScriptRoot '..\..'),
    [switch]$ScaledPptLimit,
    [string]$CompareWith = '',
    [ValidateRange(3,200)][int]$Samples = 25
)
# Run against temporary source slices. No WinForms, real clipboard, tray, desktop or agent.
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$work = Join-Path ([IO.Path]::GetTempPath()) ('ClipProbe-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $work
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
function Export-ProbeSources([string]$project, [string]$ns) {
    $sourceDir = Join-Path $project 'src'
    $output = Join-Path $work $ns
    $null = New-Item -ItemType Directory -Path $output
    function Read-Part([string]$file) { [IO.File]::ReadAllText((Join-Path $sourceDir ($file + '.cs'))) }
    function Save-Part([string]$file,[string]$s) {
        $s = $s.Replace('namespace TableClipImg','namespace '+$ns)
        if ($s -match 'DllImport\("(?!kernel32.dll".*Global(?:Free|Alloc|Size|Lock|Unlock))|System.Windows.Forms.Clipboard|Process\.GetProcess\w*\(|Registry\.LocalMachine') {
            throw "Isolation check failed on $file"
        }
        [IO.File]::WriteAllText((Join-Path $output ($file + '.cs')), $s)
    }
    function Section([string]$s,[string]$start,[string]$stop) {
        $i = $s.IndexOf($start)
        if ($i -lt 0) { throw "Missing $start" }
        $j = $s.IndexOf($stop,$i)
        if ($j -lt 0) { throw "Missing $stop" }
        return $s.Substring($i,$j-$i)
    }
    $s = (Read-Part 'Win32Native').Replace('static class Win32Native','static partial class Win32Native')
    $s = $s -replace '(?m)^.*\[DllImport.*extern (?!.*\bGlobal(Free|Alloc|Size|Lock|Unlock)\().*$', ''
    foreach ($op in 'GlobalAlloc','GlobalFree') {
        $s = $s.Replace("extern IntPtr $op(", "extern IntPtr Native$op(")
        $s = $s.Replace(('SetLastError = true)] public static extern IntPtr Native'+$op+'('),('EntryPoint = "'+$op+'", SetLastError = true)] public static extern IntPtr Native'+$op+'('))
    }
    Save-Part 'Win32Native' $s
    $s = Read-Part 'NativeClipboard'
    $s = (Section $s 'using System;' 'public static string GetProcessNameByPid') +
        'public static string GetProcessNameByPid(uint pid) { return ""; }' +
        (Section $s 'public static string GetProcessNameFromWindow' 'public static Bitmap TryReadClipboardImage') +
        (Section $s 'public static Bitmap DecodeDibToBitmap' '/// Zero-Accessibility-Impact') + '}'
    Save-Part 'NativeClipboard' $s
    if (Test-Path -LiteralPath (Join-Path $sourceDir 'ScreenshotTransfer.cs')) {
        Save-Part 'ScreenshotTransfer' (Read-Part 'ScreenshotTransfer')
    }
    $s = Read-Part 'RemoteFilePasteBridge'
    $s = (Section $s 'using System;' 'private static bool DetectCloudPcGuestUncached') +
        'private static bool DetectCloudPcGuestUncached() { return false; } internal static bool IsProcessRunning(string p) { return false; }' +
        $s.Substring($s.IndexOf('public static bool IsRemoteImagePrefetchOwner'))
    Save-Part 'RemoteFilePasteBridge' $s
    if (Test-Path -LiteralPath (Join-Path $sourceDir 'MappedFileTransfer.cs')) {
        Save-Part 'MappedFileTransfer' ((Read-Part 'MappedFileTransfer').Replace('using F = TableClipImg.', 'using F = '+$ns+'.'))
    }
    $ppt = Read-Part 'PptClipboardBridge'
    if ($ScaledPptLimit) {
        $cap = 'MaxPacketBytes = 64 * 1024 * 1024'
        if (!$ppt.Contains($cap)) { throw 'Check the maximum PPT packet size' }
        $ppt = $ppt.Replace($cap,'MaxPacketBytes = 64 * 1024')
    }
    Save-Part 'PptClipboardBridge' $ppt
    Save-Part 'FastGdiTableRenderer' (Read-Part 'FastGdiTableRenderer')
    $s = (Section (Read-Part 'AppSettings') 'using System;' 'private static string _cachedDataDir') +
        '} public static class AppLogger { public static void Log(string msg) {} }' +
        (Section (Read-Part 'TableRenderer') 'public class RenderResult' 'public class OffscreenRenderForm') +
        (Section (Read-Part 'ModifierKeyGuard') 'public enum PasteIntentKind' 'public class ModifierHealEvent') + '}'
    Save-Part 'Models' $s
    $s = Read-Part 'TrayAppContext'
    $models = (Section $s 'using System;' 'public class ClipboardListenerWindow') +
        (Section $s 'public enum LazyTableKind' 'public class TrayAppContext') + '}'
    Save-Part 'Coordinators' $models
    # Reuse the in-memory IDataObject/IStream supplied by the original file-bridge tests.
    # The only clipboard boundary in this assembly is ClipboardDouble.
    $fixtures = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\SnapDeckTests.cs'))
    $mock = Section $fixtures 'private sealed class MockVirtualFileSpec' 'private static string ComputeSha256Hex'
    $mock = $mock.Replace('GlobalAlloc(', 'W.GlobalAlloc(').Replace('GlobalLock(', 'W.GlobalLock(').Replace('GlobalUnlock(', 'W.GlobalUnlock(')
    Save-Part 'StreamFixtures' ('using System; using System.IO; namespace TableClipImg { using W = Win32Native; internal static partial class Checks {' +
        'static int SHCreateStdEnumFmtEtc(int count, System.Runtime.InteropServices.ComTypes.FORMATETC[] fmt, out System.Runtime.InteropServices.ComTypes.IEnumFORMATETC result) { throw new NotSupportedException(); }' +
        $mock + '}}')
    foreach ($name in 'ClipboardDouble','Checks') {
        Save-Part $name ([IO.File]::ReadAllText((Join-Path $PSScriptRoot ($name+'.cs'))))
    }
    Get-ChildItem -LiteralPath $output -Filter '*.cs' | ForEach-Object { $_.FullName }
}
try {
    $env:TEMP = $env:TMP = $work
    $files = @(Export-ProbeSources $Source 'TableClipImg')
    if ($ScaledPptLimit) {
        if ($CompareWith) { throw 'Compare only with production capacity' }
        $files += '/define:SCALED_LIMIT'
    }
    if ($CompareWith) {
        $files += @(Export-ProbeSources $CompareWith 'ReferenceClip')
        $files += '/define:COMPARE'
    }
    $exe = Join-Path $work 'Probe.exe'
    & $csc /nologo /utf8output /nowarn:0649 /optimize+ /platform:x64 /codepage:65001 /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll "/out:$exe" (Join-Path $PSScriptRoot 'Probe.cs') @files
    if ($LASTEXITCODE) { throw 'Probe compilation failed' }
    & $exe $Samples
    if ($LASTEXITCODE) { throw 'One or more assertions failed' }
}
finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
    $abs = (Resolve-Path -LiteralPath $work).Path
    if ((Split-Path $abs -Leaf) -match '^ClipProbe-[0-9a-f]{32}$' -and $abs -eq $work) { Remove-Item -Recurse -Force -LiteralPath $abs }
}
