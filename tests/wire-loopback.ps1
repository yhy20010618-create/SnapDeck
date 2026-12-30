$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$root = $env:WIRE_TEST_ROOT
if ($env:WIRE_TEST_ENDPOINT -notmatch '^ws://127\.0\.0\.1:\d+/v1$' -or $env:WIRE_TEST_OWNER -notmatch '^[a-f0-9]{64}$' -or
    !(Test-Path -LiteralPath $root -PathType Container) -or (Get-ChildItem -Force -LiteralPath $root)) {throw 'Requires an isolated test directory and local relay'}
$raw = [Text.Encoding]::UTF8.GetBytes($env:WIRE_TEST_ENDPOINT+'|'+$env:WIRE_TEST_OWNER)
$sealed = [Security.Cryptography.ProtectedData]::Protect($raw,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
[IO.File]::WriteAllBytes((Join-Path $root 'wire-owner.bin'),$sealed)
$exe = Join-Path $root 'WireTests.exe'
& (Join-Path $PSScriptRoot '..\build.ps1') -WithTests -OutExePath $exe
$runner = Join-Path $root 'WireDialog.cs'
$dialog = Join-Path $root 'WireDialog.exe'
[IO.File]::WriteAllText($runner,'class Runner { [System.STAThread] static int Main() { try { TableClipImg.WireDialogTests.Run(); return 0; } catch (System.Exception e) { System.Console.WriteLine(e); return 1; } } }')
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" '/nologo' '/platform:x64' "/out:$dialog" "/r:$exe" $runner
if ($LASTEXITCODE) {throw 'Dialog runner build failed'}
& $dialog
if ($LASTEXITCODE) {throw 'Dialog tests failed'}
$suite = ([Reflection.Assembly]::LoadFrom($exe)).GetType('TableClipImg.WireTransferTests',$true)
try { $suite.GetMethod('Run').Invoke($null,@($root)) }
catch { Write-Output $_.Exception.GetBaseException().StackTrace; throw }
