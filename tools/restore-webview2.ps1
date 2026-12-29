# SPDX-License-Identifier: MPL-2.0
# Restore the exact x64 SDK files used by SnapDeck. No admin rights required.
param([string]$PackagePath = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$vendor = Join-Path $root 'vendor'
$version = '1.0.2903.40'
$expected = 'EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74'
$url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg"
$files = [ordered]@{
    'lib/net462/Microsoft.Web.WebView2.Core.dll' = '88A3B62F45225A811CDB85DF6DFD95C2BFF9A0E43E3B04F813B125EACA56CC9F'
    'lib/net462/Microsoft.Web.WebView2.WinForms.dll' = '29FC954C3FDE1749817D158F3DD5EBE9EFD3B3CE9708D86092FB1E9F023A1CB0'
    'build/native/x64/WebView2Loader.dll' = '462B36FD1BE6CA9F7563466A89E57C41EF4A4DEF3E0A84FA885D203AEA4A3AAF'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stage = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('snapdeck-sdk-' + [guid]::NewGuid().ToString('N')))
try {
    if (!$PackagePath) {
        $PackagePath = Join-Path $stage.FullName 'sdk.nupkg'
        & curl.exe --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --retry 2 --max-time 150 -o $PackagePath $url
        if ($LASTEXITCODE) { throw 'WebView2 SDK download failed. Supply a local .nupkg with -PackagePath.' }
    }
    $pkg = (Resolve-Path -LiteralPath $PackagePath).Path
    if ((Get-FileHash -LiteralPath $pkg -Algorithm SHA256).Hash -ne $expected) { throw 'Unexpected SDK package digest' }
    $zip = [IO.Compression.ZipFile]::OpenRead($pkg)
    try {
        foreach ($name in (@($files.Keys) + @('LICENSE.txt', 'NOTICE.txt'))) {
            $entry = $zip.GetEntry($name)
            if (!$entry) { throw "Missing $name" }
            $out = Join-Path $stage.FullName $entry.Name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $out)
            if ($files[$name] -and (Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash -ne $files[$name]) {
                throw "Unexpected digest for $name"
            }
        }
    } finally { $zip.Dispose() }
    $null = New-Item -ItemType Directory -Force -Path $vendor
    foreach ($name in (@($files.Keys) + @('LICENSE.txt', 'NOTICE.txt'))) {
        $leaf = [IO.Path]::GetFileName($name)
        Copy-Item -LiteralPath (Join-Path $stage.FullName $leaf) -Destination (Join-Path $vendor $leaf) -Force
    }
    Write-Output "Verified Microsoft.Web.WebView2 $version (net462, x64)."
} finally {
    if ($stage.Parent.FullName -eq [IO.Path]::GetTempPath().TrimEnd('\') -and $stage.Name -match '^snapdeck-sdk-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $stage.FullName -Recurse -Force
    }
}
