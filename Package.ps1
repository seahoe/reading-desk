param(
    [string]$Version = '1.0.0',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

function Get-Sha256([string]$Path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($Path)
        try {
            $bytes = $sha.ComputeHash($stream)
        } finally {
            $stream.Dispose()
        }
    } finally {
        $sha.Dispose()
    }
    return ([System.BitConverter]::ToString($bytes) -replace '-', '')
}

$dist = Join-Path $PSScriptRoot 'dist'
$null = New-Item -ItemType Directory -Force $dist
$exe = Join-Path $dist 'ReadingDesk.exe'

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -OutputName 'dist\ReadingDesk.exe' -Version $Version
}
if (!(Test-Path -LiteralPath $exe)) {
    throw "Executable not found: $exe. Run the build first or omit -SkipBuild."
}

$stage = Join-Path ([IO.Path]::GetTempPath()) ('ReadingDesk-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Force $stage
try {
    Copy-Item -LiteralPath $exe -Destination (Join-Path $stage 'ReadingDesk.exe')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $stage
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $stage
    $zipPath = Join-Path $dist "ReadingDesk-$Version-win-x64.zip"
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}

$zip = New-Object System.IO.FileInfo($zipPath)
$hash = Get-Sha256 $zipPath
Write-Host ("Package:  {0}" -f $zip.FullName)
Write-Host ("Size:     {0:N0} bytes" -f $zip.Length)
Write-Host ("SHA256:   {0}" -f $hash)
