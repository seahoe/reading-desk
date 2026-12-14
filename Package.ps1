param(
    [string]$Version = '1.0.0',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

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
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zipPath -CompressionLevel Optimal
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}

$zip = Get-Item -LiteralPath $zipPath
$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
Write-Host ("Package:  {0}" -f $zip.FullName)
Write-Host ("Size:     {0:N0} bytes" -f $zip.Length)
Write-Host ("SHA256:   {0}" -f $hash)
