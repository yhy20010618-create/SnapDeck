# Run from a private TEMP checkout, never from the live SnapDeck instance.
param(
    [string]$Source = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)),
    [string]$Output = (Join-Path ([IO.Path]::GetTempPath()) ('SnapDeck-pixels-' + [guid]::NewGuid().ToString('N'))),
    [string]$Edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe',
    [string]$Reference = ''
)
$ErrorActionPreference = 'Stop'
$Source = (Resolve-Path -LiteralPath $Source).ProviderPath
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Provide a fresh output directory' }
if (-not (Test-Path -LiteralPath $Edge)) { throw 'Local Edge is required' }
$null = New-Item -ItemType Directory -Path $Output
$build = Join-Path ([IO.Path]::GetTempPath()) ('RendererFidelity-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $build
$previous = @($env:TEMP,$env:TMP,$env:WEBVIEW2_USER_DATA_FOLDER,$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS)
function Get-RendererExcerpt([string]$File, [string]$Start, [string]$Stop) {
    $s = [IO.File]::ReadAllText((Join-Path $Source $File))
    $i = $s.IndexOf($Start,[StringComparison]::Ordinal)
    $end = $s.IndexOf($Stop,$i+1,[StringComparison]::Ordinal)
    if ($i -lt 0 -or $end -le $i) {throw "Missing renderer dependency $Start"}
    return $s.Substring($i,$end-$i)
}
try {
    $env:TEMP = $env:TMP = $build
    $env:WEBVIEW2_USER_DATA_FOLDER = Join-Path $build 'WV'
    $env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = '--disable-background-networking --disable-sync --disable-component-update --disable-features=msEdgeSidebarV2,msEdgeShoppingAssistant --disable-breakpad --no-first-run --proxy-server=127.0.0.1:9 --host-resolver-rules="MAP * ~NOTFOUND"'
    # Extract only pure helper methods. No Program entry point, tray, updater, settings I/O or OS clipboard.
    $pieces = @(
        'using System; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices;'
        Get-RendererExcerpt 'src/AppSettings.cs' 'namespace TableClipImg' 'private static string _cachedDataDir'
        'public static string DataDir { get {return System.IO.Path.GetTempPath();} } }'
        'static class AppLogger { public static void Log(string message){Console.WriteLine(message);} }'
        'static class NativeClipboard {'
        Get-RendererExcerpt 'src/NativeClipboard.cs' 'public static byte[] ConvertBitmap24ToDib' 'public static byte[] ConvertPngToWhiteBgDib24'
        '} static class Win32Native {'
        Get-RendererExcerpt 'src/Win32Native.cs' 'public static void WriteUInt32LE' 'public static string DecodeUtf8OrUtf16'
        '} static class Program { [DllImport("user32.dll")] internal static extern uint GetGuiResources(IntPtr h, uint f); }'
        'internal static partial class SnapDeckSelfTests {'
        Get-RendererExcerpt 'tests/SnapDeckTests.cs' 'private static bool HasColorNear' 'private static int RunWordTableTest'
        'internal static int Legacy(string file) { return RunV3314OnlineTableStyleTest(file); } } }'
    )
    $helper = Join-Path $build 'Helpers.cs'
    $pieces | Set-Content -LiteralPath $helper -Encoding UTF8
    foreach ($dll in 'Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll') {
        Copy-Item -LiteralPath (Join-Path $Source "vendor\$dll") -Destination $build
    }
    $exe = Join-Path $build 'RendererFidelity.exe'
    $files = @($helper, "$Source\src\TableRenderer.cs", "$Source\src\FastGdiTableRenderer.cs",
        "$Source\tests\V3314OnlineTableStyleTests.cs", "$PSScriptRoot\RendererFidelityTests.cs")
    & 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' '/nologo' '/platform:x64' '/target:exe' '/optimize+' '/utf8output' '/codepage:65001' '/define:SNAPDECK_TESTS' "/out:$exe" '/r:System.Drawing.dll' '/r:System.Windows.Forms.dll' '/r:System.Web.Extensions.dll' "/r:$build\Microsoft.Web.WebView2.Core.dll" "/r:$build\Microsoft.Web.WebView2.WinForms.dll" $files
    if ($LASTEXITCODE -ne 0) { throw 'Renderer compilation failed' }
    & $exe $Output $Edge $Reference
    if ($LASTEXITCODE -ne 0) { throw "Pixel assertions failed. See $Output" }
} finally {
    $env:TEMP,$env:TMP,$env:WEBVIEW2_USER_DATA_FOLDER,$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = $previous
    $full = (Resolve-Path -LiteralPath $build).ProviderPath
    if ($full -eq $build -and (Split-Path -Parent $full) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and (Split-Path -Leaf $full) -match '^RendererFidelity-[0-9a-f]{32}$') {
        for ($i=0; $i -lt 20 -and (Test-Path -LiteralPath $full); $i++) {
            Start-Sleep -Milliseconds 250
            Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction SilentlyContinue
        }
        if (Test-Path -LiteralPath $full) {Write-Warning "Profile still busy: $full"}
    }
}
