# Run once on the Windows computer that owns your private relay.
param([Parameter(Mandatory=$true)][uri]$Endpoint)
$ErrorActionPreference = 'Stop'
if ($Endpoint.Scheme -ne 'wss' -or $Endpoint.Query -or $Endpoint.UserInfo -or $Endpoint.Fragment -or
    $Endpoint.AbsoluteUri.Length -gt 512) {throw 'Use your own wss://host/path endpoint'}
Add-Type -AssemblyName System.Security
$dir = Join-Path $env:LOCALAPPDATA 'TableClipImg'
$null = New-Item -ItemType Directory -Force -Path $dir
$path = Join-Path $dir 'wire-owner.bin'
if ((Test-Path -LiteralPath $path) -or (Test-Path -LiteralPath (Join-Path $dir 'wire-pair.bin'))) {
    throw 'Device is already provisioned or paired'
}
$random = [Security.Cryptography.RandomNumberGenerator]::Create()
$bytes = New-Object byte[] 32
$random.GetBytes($bytes)
$random.Dispose()
$owner = [BitConverter]::ToString($bytes).Replace('-','').ToLowerInvariant()
$hash = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::ASCII.GetBytes($owner))
$clear = [Text.Encoding]::UTF8.GetBytes($Endpoint.AbsoluteUri+'|'+$owner)
$locked = [Security.Cryptography.ProtectedData]::Protect($clear,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
$stream = [IO.File]::Open($path,[IO.FileMode]::CreateNew)
try { $stream.Write($locked,0,$locked.Length) } finally { $stream.Dispose() }
# Only the hash goes to the private relay.
'SNAPDECK_OWNER_HASH='+[BitConverter]::ToString($hash).Replace('-','').ToLowerInvariant()
