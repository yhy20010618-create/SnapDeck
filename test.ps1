param(
    [string]$Filter = ""
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$tmpDir = Join-Path $root '.tmp'
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

$testExe = Join-Path $tmpDir 'SnapDeckTests.exe'
$reportDir = Join-Path $tmpDir 'test-reports'
New-Item -ItemType Directory -Force -Path $reportDir | Out-Null

& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'build.ps1') -WithTests -OutExePath $testExe
if ($LASTEXITCODE -ne 0) { throw "Test build failed!" }

$sampleHtml = Join-Path $tmpDir 'sample_table.html'
@"
<html><body>
<table style="border-collapse:collapse;font-family:'Microsoft YaHei',sans-serif;font-size:13px">
  <tr style="background:#1a73e8;color:#fff;font-weight:bold">
    <th style="border:1px solid #d0d7de;padding:6px 12px">部门</th>
    <th style="border:1px solid #d0d7de;padding:6px 12px">Q1营收(万)</th>
    <th style="border:1px solid #d0d7de;padding:6px 12px">Q2营收(万)</th>
    <th style="border:1px solid #d0d7de;padding:6px 12px">环比增速</th>
  </tr>
  <tr>
    <td style="border:1px solid #d0d7de;padding:6px 12px">政企事业部</td>
    <td style="border:1px solid #d0d7de;padding:6px 12px;text-align:right">1,280.5</td>
    <td style="border:1px solid #d0d7de;padding:6px 12px;text-align:right">1,562.8</td>
    <td style="border:1px solid #d0d7de;padding:6px 12px;color:#0a7d34">+22.0%</td>
  </tr>
  <tr style="background:#f6f8fa">
    <td style="border:1px solid #d0d7de;padding:6px 12px">云计算中心</td>
    <td style="border:1px solid #d0d7de;padding:6px 12px;text-align:right">980.0</td>
    <td style="border:1px solid #d0d7de;padding:6px 12px;text-align:right">1,145.6</td>
    <td style="border:1px solid #d0d7de;padding:6px 12px;color:#0a7d34">+16.9%</td>
  </tr>
</table>
</body></html>
"@ | Out-File -FilePath $sampleHtml -Encoding UTF8

$privKey = Join-Path $root 'private\release-signing-key.xml'
$updaterArgs = if (Test-Path $privKey) { @('--test-updater', (Join-Path $reportDir 'updater.txt'), $privKey) } else { @('--test-updater', (Join-Path $reportDir 'updater.txt')) }

$suites = @(
    @{ Name = 'selftest-gdi';           Args = @('--selftest-gdi', $sampleHtml, (Join-Path $reportDir 'selftest.png'), '--scale', '1.5'); Report = '' }
    @{ Name = 'stress-gdi';             Args = @('--stress-gdi', $sampleHtml, (Join-Path $reportDir 'stress_gdi.txt')); Report = (Join-Path $reportDir 'stress_gdi.txt') }
    @{ Name = 'roundtrip';              Args = @('--test-roundtrip', (Join-Path $reportDir 'roundtrip.txt')); Report = (Join-Path $reportDir 'roundtrip.txt') }
    @{ Name = 'doubao-compat';          Args = @('--test-doubao-compat', (Join-Path $reportDir 'doubao.txt')); Report = (Join-Path $reportDir 'doubao.txt') }
    @{ Name = 'icon';                   Args = @('--test-icon', (Join-Path $reportDir 'icon.txt')); Report = (Join-Path $reportDir 'icon.txt') }
    @{ Name = 'ppt-bridge';             Args = @('--test-ppt-bridge', (Join-Path $reportDir 'ppt.txt')); Report = (Join-Path $reportDir 'ppt.txt') }
    @{ Name = 'key-guard';              Args = @('--test-key-guard', (Join-Path $reportDir 'keyguard.txt')); Report = (Join-Path $reportDir 'keyguard.txt') }
    @{ Name = 'updater';                Args = $updaterArgs; Report = (Join-Path $reportDir 'updater.txt') }
    @{ Name = 'ocr';                    Args = @('--test-ocr', (Join-Path $reportDir 'ocr.txt')); Report = (Join-Path $reportDir 'ocr.txt') }
    @{ Name = 'scroll-stitch';          Args = @('--test-scroll-stitch', (Join-Path $reportDir 'scroll.txt')); Report = (Join-Path $reportDir 'scroll.txt') }
    @{ Name = 'annotations';            Args = @('--test-annotations', (Join-Path $reportDir 'annotations.txt')); Report = (Join-Path $reportDir 'annotations.txt') }
    @{ Name = 'hotkey-routing';         Args = @('--test-hotkey-routing', (Join-Path $reportDir 'hotkey.txt')); Report = (Join-Path $reportDir 'hotkey.txt') }
    @{ Name = 'pin-card';               Args = @('--test-pin-card', (Join-Path $reportDir 'pincard.txt')); Report = (Join-Path $reportDir 'pincard.txt') }
    @{ Name = 'v3-fixes';               Args = @('--test-v3-fixes', (Join-Path $reportDir 'v3fixes.txt')); Report = (Join-Path $reportDir 'v3fixes.txt') }
    @{ Name = 'v31-perf-ux';            Args = @('--test-v31-perf-ux', (Join-Path $reportDir 'v31perf.txt')); Report = (Join-Path $reportDir 'v31perf.txt') }
    @{ Name = 'ppocr-accuracy';         Args = @('--test-ppocr-accuracy', (Join-Path $reportDir 'ppocr.txt')); Report = (Join-Path $reportDir 'ppocr.txt') }
    @{ Name = 'file-bridge';            Args = @('--test-file-bridge', (Join-Path $reportDir 'filebridge.txt')); Report = (Join-Path $reportDir 'filebridge.txt') }
    @{ Name = 'locked-shadow';          Args = @('--test-locked-shadow', (Join-Path $reportDir 'lockedshadow.txt')); Report = (Join-Path $reportDir 'lockedshadow.txt') }
    @{ Name = 'remote-img-prefetch';    Args = @('--test-remote-img-prefetch', (Join-Path $reportDir 'remoteimg.txt')); Report = (Join-Path $reportDir 'remoteimg.txt') }
    @{ Name = 'word-table';             Args = @('--test-word-table', (Join-Path $reportDir 'wordtable.txt')); Report = (Join-Path $reportDir 'wordtable.txt') }
    @{ Name = 'ai-chat-projection';     Args = @('--test-ai-chat-projection', (Join-Path $reportDir 'aichat.txt')); Report = (Join-Path $reportDir 'aichat.txt') }
    @{ Name = 'v337-local-sheet-perf';  Args = @('--test-v337-local-sheet-perf', (Join-Path $reportDir 'v337.txt')); Report = (Join-Path $reportDir 'v337.txt') }
    @{ Name = 'v338-scroll-capture';    Args = @('--test-v338-scroll-capture', (Join-Path $reportDir 'v338.txt')); Report = (Join-Path $reportDir 'v338.txt') }
    @{ Name = 'v339-scroll-preview';    Args = @('--test-v339-scroll-preview', (Join-Path $reportDir 'v339.txt')); Report = (Join-Path $reportDir 'v339.txt') }
    @{ Name = 'v3310-cross-machine';    Args = @('--test-v3310-cross-machine', (Join-Path $reportDir 'v3310.txt')); Report = (Join-Path $reportDir 'v3310.txt') }
    @{ Name = 'v3311-remote-table-echo'; Args = @('--test-v3311-remote-table-echo', (Join-Path $reportDir 'v3311.txt')); Report = (Join-Path $reportDir 'v3311.txt') }
    @{ Name = 'v3313-local-host-guard'; Args = @('--test-v3313-local-host-guard', (Join-Path $reportDir 'v3313.txt')); Report = (Join-Path $reportDir 'v3313.txt') }
    @{ Name = 'v3314-archive-file-copy'; Args = @('--test-v3314-archive-file-copy', (Join-Path $reportDir 'v3314_file.txt')); Report = (Join-Path $reportDir 'v3314_file.txt') }
    @{ Name = 'v3314-online-table-style'; Args = @('--test-v3314-online-table-style', (Join-Path $reportDir 'v3314_table.txt')); Report = (Join-Path $reportDir 'v3314_table.txt') }
)

$passed = 0
$failed = @()
$totalSw = [System.Diagnostics.Stopwatch]::StartNew()

foreach ($s in $suites) {
    if ($Filter -and ($s.Name -notlike "*$Filter*")) { continue }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $testExe -ArgumentList $s.Args -PassThru -Wait
    $sw.Stop()
    $rc = $p.ExitCode
    $firstLine = ""
    if ($s.Report -and (Test-Path $s.Report)) {
        $firstLine = (Get-Content $s.Report -Encoding UTF8 | Select-Object -First 1)
    }
    if ($rc -eq 0) {
        $passed++
        Write-Output ("[PASS] {0,-24} ({1,5} ms) {2}" -f $s.Name, $sw.ElapsedMilliseconds, $firstLine)
    } else {
        $failed += $s.Name
        Write-Output ("[FAIL] {0,-24} ({1,5} ms) rc={2} {3}" -f $s.Name, $sw.ElapsedMilliseconds, $rc, $firstLine)
        if ($s.Report -and (Test-Path $s.Report)) {
            Get-Content $s.Report -Encoding UTF8 | ForEach-Object { Write-Output "       $_" }
        }
    }
}

$totalSw.Stop()
Write-Output ("=== Summary: {0} passed, {1} failed in {2:N1}s ===" -f $passed, $failed.Count, $totalSw.Elapsed.TotalSeconds)
if ($failed.Count -gt 0) {
    Write-Output ("Failed suites: " + ($failed -join ', '))
    exit 1
}
exit 0
