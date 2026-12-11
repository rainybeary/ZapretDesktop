$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Create-SafeZipArchive($sourceDir, $destZip, $excludeRegex) {
    if (Test-Path $destZip) { Remove-Item $destZip -Force }
    $zip = [System.IO.Compression.ZipFile]::Open($destZip, [System.IO.Compression.ZipArchiveMode]::Create)
    $files = Get-ChildItem -Path $sourceDir -Recurse -File
    $count = 0
    foreach ($file in $files) {
        $relPath = $file.FullName.Substring($sourceDir.Length).TrimStart('\', '/')
        if ($excludeRegex -and $relPath -match $excludeRegex) {
            continue
        }
        $entry = $zip.CreateEntry($relPath, [System.IO.Compression.CompressionLevel]::Optimal)
        $inStream = [System.IO.FileStream]::new($file.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        $outStream = $entry.Open()
        try {
            $inStream.CopyTo($outStream)
        } finally {
            $outStream.Dispose()
            $inStream.Dispose()
        }
        $count++
    }
    $zip.Dispose()
    Write-Host "  Compressed $count files into $(Split-Path -Leaf $destZip)"
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
if (-not $scriptDir) { $scriptDir = (Get-Location).Path }

Write-Host "Packing payloads from: $scriptDir"

$parentDir = Join-Path $scriptDir ".."
$zapretDir = Get-ChildItem -Path $parentDir -Directory | 
    Where-Object { 
        $_.Name -ne "ZapretGUI" -and 
        $_.Name -ne "Release" -and 
        $_.Name -ne "_backups" -and 
        ($_.Name -like "zapret*" -or $_.Name -like "ZapretUI*") -and 
        (Test-Path (Join-Path $_.FullName "bin\winws2.exe")) 
    } | 
    Sort-Object LastWriteTime -Descending | 
    Select-Object -First 1

if (-not $zapretDir) {
    throw "Valid Zapret 2 backend directory containing bin\winws2.exe not found in $parentDir"
}

Write-Host "Found Zapret backend directory: $($zapretDir.FullName)"

$payloadDir = Join-Path $scriptDir "Payload"
if (-not (Test-Path $payloadDir)) {
    New-Item -ItemType Directory -Path $payloadDir -Force | Out-Null
}

$zapretZip = Join-Path $payloadDir "zapret.zip"
Write-Host "Compressing Zapret backend..."
$excludeRegex = '(?i)(^ZapretDesktop.*\.exe|\.old$|^tgproxy\\|^app_icon\.|^\.git|\.zip$|\.log$|\.tmp$|lists[\\/].*-user\.txt$|ipset-all\.txt\.backup$|utils[\\/].*\.enabled$|utils[\\/]test results[\\/]|__pycache__)'
Create-SafeZipArchive $zapretDir.FullName $zapretZip $excludeRegex

# Locate tgproxy directory
$tgproxyDir = Join-Path $scriptDir "tgproxy"
if (-not (Test-Path $tgproxyDir)) {
    $tgproxyDir = Join-Path $parentDir "tgproxy"
}
if (-not (Test-Path $tgproxyDir)) {
    throw "Directory tgproxy not found"
}

Write-Host "Compressing Telegram proxy from $($tgproxyDir)..."
$tgproxyZip = Join-Path $payloadDir "tgproxy.zip"
Create-SafeZipArchive $tgproxyDir $tgproxyZip ""

Write-Host "Payloads successfully packed:"
Get-Item $zapretZip, $tgproxyZip | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
