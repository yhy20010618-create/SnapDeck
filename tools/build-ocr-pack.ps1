param(
    [string]$ModelDir = (Join-Path $env:TEMP 'snapdeck_v32_verify\raw_models'),
    [Parameter(Mandatory=$true)][string]$RuntimeDir,
    [string]$OutZip = (Join-Path $env:TEMP 'snapdeck_v32_verify\snapdeck-ocr-pack-v1.zip'),
    [switch]$InstallLocal
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$expectedDetSha = '4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae'
$expectedRecSha = '5825fc7ebf84ae7a412be049820b4d86d77620f204a041697b0494669b1742c5'

$detUrl = 'https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/det/ch_PP-OCRv5_det_mobile.onnx'
$recUrl = 'https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile.onnx'

New-Item -ItemType Directory -Force -Path $ModelDir | Out-Null

function Get-Sha256Lower([string]$Path) {
    return (Get-FileHash -Path $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Ensure-ModelFile([string]$Path, [string]$Url, [string]$ExpectedSha) {
    if (-not (Test-Path $Path)) {
        Write-Output "Downloading $(Split-Path -Leaf $Path) ..."
        curl.exe -sSL -o $Path $Url
        if ($LASTEXITCODE -ne 0) { throw "Download failed: $Url" }
    }
    $actual = Get-Sha256Lower $Path
    if ($actual -ne $ExpectedSha) {
        throw "SHA-256 mismatch for ${Path}: expected $ExpectedSha, got $actual"
    }
}

$detSrc = Join-Path $ModelDir 'ch_PP-OCRv5_det_mobile.onnx'
$recSrc = Join-Path $ModelDir 'ch_PP-OCRv5_rec_mobile.onnx'
Ensure-ModelFile -Path $detSrc -Url $detUrl -ExpectedSha $expectedDetSha
Ensure-ModelFile -Path $recSrc -Url $recUrl -ExpectedSha $expectedRecSha

$dllNames = @(
    'onnxruntime.dll',
    'vcruntime140.dll',
    'vcruntime140_1.dll',
    'msvcp140.dll',
    'msvcp140_1.dll'
)

foreach ($dllName in $dllNames) {
    $dllPath = Join-Path $RuntimeDir $dllName
    if (-not (Test-Path $dllPath)) {
        throw "Missing Microsoft-signed runtime DLL: $dllPath"
    }
    $sig = Get-AuthenticodeSignature -FilePath $dllPath
    if ($sig.Status -ne 'Valid') {
        throw "DLL Authenticode signature is NOT Valid ($($sig.Status)): $dllPath"
    }
    $subj = if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { '' }
    if ($subj -notmatch 'O=Microsoft Corporation') {
        throw "DLL signer is NOT Microsoft Corporation ($subj): $dllPath"
    }
    Write-Output ("[OK] Signed DLL verified: {0} ({1:N0} bytes) | {2}" -f $dllName, (Get-Item $dllPath).Length, $subj)
}

$stageDir = Join-Path $env:TEMP ('snapdeck_ocr_pack_stage_' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

try {
    $manifestFiles = @()

    $allSources = @(
        @{ Name = 'onnxruntime.dll'; Src = (Join-Path $RuntimeDir 'onnxruntime.dll') },
        @{ Name = 'vcruntime140.dll'; Src = (Join-Path $RuntimeDir 'vcruntime140.dll') },
        @{ Name = 'vcruntime140_1.dll'; Src = (Join-Path $RuntimeDir 'vcruntime140_1.dll') },
        @{ Name = 'msvcp140.dll'; Src = (Join-Path $RuntimeDir 'msvcp140.dll') },
        @{ Name = 'msvcp140_1.dll'; Src = (Join-Path $RuntimeDir 'msvcp140_1.dll') },
        @{ Name = 'ch_PP-OCRv5_det_mobile.onnx'; Src = $detSrc },
        @{ Name = 'ch_PP-OCRv5_rec_mobile.onnx'; Src = $recSrc }
    )

    foreach ($item in $allSources) {
        $dst = Join-Path $stageDir $item.Name
        Copy-Item -Path $item.Src -Destination $dst -Force
        $fi = Get-Item $dst
        $sha = Get-Sha256Lower $dst
        $manifestFiles += [ordered]@{
            name   = $item.Name
            size   = [int64]$fi.Length
            sha256 = $sha
        }
    }

    # Include license/notices if available alongside runtime DLLs
    foreach ($notice in @('LICENSE-onnxruntime.txt', 'LICENSE-PaddleOCR.txt', 'ThirdPartyNotices-onnxruntime.txt')) {
        $nSrc = Join-Path $RuntimeDir $notice
        if (Test-Path $nSrc) {
            Copy-Item -Path $nSrc -Destination (Join-Path $stageDir $notice) -Force
        }
    }

    $ortVer = (Get-Item (Join-Path $stageDir 'onnxruntime.dll')).VersionInfo.FileVersion
    $manifestObj = [ordered]@{
        packVersion = 1
        packId      = 'ocr-pack-v1'
        engine      = 'PP-OCRv5'
        ortVersion  = $ortVer
        files       = $manifestFiles
    }

    $manifestJson = $manifestObj | ConvertTo-Json -Depth 5
    [System.IO.File]::WriteAllText((Join-Path $stageDir 'manifest.json'), $manifestJson, (New-Object Text.UTF8Encoding($false)))

    $outParent = Split-Path -Parent $OutZip
    if ($outParent) { New-Item -ItemType Directory -Force -Path $outParent | Out-Null }
    if (Test-Path $OutZip) { Remove-Item $OutZip -Force }

    # Deterministic zip creation with Optimal compression
    $zipFs = [System.IO.File]::Open($OutZip, [System.IO.FileMode]::Create)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($zipFs, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            $stagedFiles = Get-ChildItem -Path $stageDir -File | Sort-Object Name
            foreach ($f in $stagedFiles) {
                $entry = $archive.CreateEntry($f.Name, [System.IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = New-Object DateTimeOffset(2026, 12, 17, 0, 0, 0, [TimeSpan]::Zero)
                $es = $entry.Open()
                try {
                    $fsIn = [System.IO.File]::OpenRead($f.FullName)
                    try { $fsIn.CopyTo($es) } finally { $fsIn.Dispose() }
                } finally {
                    $es.Dispose()
                }
            }
        } finally {
            $archive.Dispose()
        }
    } finally {
        $zipFs.Dispose()
    }

    $zipInfo = Get-Item $OutZip
    $zipSha = Get-Sha256Lower $OutZip
    Write-Output ("OCR_PACK_BUILT path={0}" -f $zipInfo.FullName)
    Write-Output ("OCR_PACK_SIZE={0} ({1:F2} MB)" -f $zipInfo.Length, ($zipInfo.Length / 1MB))
    Write-Output ("OCR_PACK_SHA256={0}" -f $zipSha)

    Write-Output "--- FILE HASHES ---"
    foreach ($mf in $manifestFiles) {
        Write-Output ("  {0,-32} size={1,10} sha256={2}" -f $mf.name, $mf.size, $mf.sha256)
    }

    if ($InstallLocal) {
        $localOcrDir = Join-Path $env:LOCALAPPDATA 'TableClipImg\ocr'
        if (Test-Path $localOcrDir) {
            Remove-Item -Path $localOcrDir -Recurse -Force
        }
        New-Item -ItemType Directory -Force -Path $localOcrDir | Out-Null
        [System.IO.Compression.ZipFile]::ExtractToDirectory($OutZip, $localOcrDir)
        Write-Output ("OCR_PACK_INSTALLED path={0}" -f $localOcrDir)
    }
} finally {
    Remove-Item -Path $stageDir -Recurse -Force -ErrorAction SilentlyContinue
}
