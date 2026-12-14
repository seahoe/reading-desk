param(
    [string]$OutputName = 'ReadingDesk.exe',
    [string]$Version = '1.0.0',
    [switch]$Clean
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

if (-not [Environment]::Is64BitOperatingSystem) {
    throw 'A 64-bit Windows installation is required to build the x64 executable.'
}
if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') {
    throw "Version must look like 1.0.0 or 1.0.0.0. Got: $Version"
}

$build = Join-Path $PSScriptRoot 'build'
$null = New-Item -ItemType Directory -Force $build

$package = Join-Path $build 'webview2.nupkg'
$webviewVersion = '1.0.3967.48'
if (!(Test-Path -LiteralPath $package)) {
    $download = "$package.download"
    try {
        [Net.ServicePointManager]::SecurityProtocol =
            [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    } catch { }
    try {
        $client = New-Object System.Net.WebClient
        try {
            $client.DownloadFile("https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$webviewVersion/microsoft.web.webview2.$webviewVersion.nupkg", $download)
        } finally {
            $client.Dispose()
        }
    } catch {
        throw "Failed to download the WebView2 SDK. Download it manually from https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$webviewVersion/microsoft.web.webview2.$webviewVersion.nupkg and save it as $package. Details: $($_.Exception.Message)"
    }
    Move-Item -LiteralPath $download -Destination $package -Force
}

if ([IO.Path]::IsPathRooted($OutputName)) {
    $exe = $OutputName
} else {
    $exe = Join-Path $PSScriptRoot $OutputName
}
$exeDirectory = Split-Path -Parent $exe
if ($exeDirectory -and !(Test-Path -LiteralPath $exeDirectory)) {
    $null = New-Item -ItemType Directory -Force $exeDirectory
}
if (Test-Path -LiteralPath $exe) {
    try {
        $stream = [IO.File]::Open($exe, [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]::None)
        $stream.Close()
    } catch {
        throw "Cannot write $exe because it is in use. Close the running ReadingDesk instance and run the build again."
    }
}

$extracted = @(
    (Join-Path $build 'Microsoft.Web.WebView2.Core.dll'),
    (Join-Path $build 'Microsoft.Web.WebView2.WinForms.dll'),
    (Join-Path $build 'WebView2Loader.dll')
)
if ($Clean) {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe -Force }
    foreach ($file in $extracted) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
try {
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
} catch {
    Remove-Item -LiteralPath $package -Force -ErrorAction SilentlyContinue
    throw "The cached WebView2 SDK package is invalid and was removed. Run the build again to download it. Details: $($_.Exception.Message)"
}
try {
    foreach ($entry in @('lib/net462/Microsoft.Web.WebView2.Core.dll',
                         'lib/net462/Microsoft.Web.WebView2.WinForms.dll',
                         'build/native/x64/WebView2Loader.dll')) {
        $name = Split-Path $entry -Leaf
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($entry), (Join-Path $build $name), $true)
    }
} finally {
    $zip.Dispose()
}

$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    throw "The 64-bit .NET Framework compiler was not found: $compiler. Install .NET Framework 4.x and try again."
}

$core = Join-Path $build 'Microsoft.Web.WebView2.Core.dll'
$forms = Join-Path $build 'Microsoft.Web.WebView2.WinForms.dll'
$loader = Join-Path $build 'WebView2Loader.dll'
$appearance = Join-Path $PSScriptRoot 'ReaderAppearance.js'
$icon = Join-Path $PSScriptRoot 'ReadingDesk.ico'
$manifest = Join-Path $PSScriptRoot 'app.manifest'
if (!(Test-Path -LiteralPath $manifest)) {
    throw "The application manifest was not found: $manifest"
}
$assembly = Join-Path $build 'AssemblyInfo.cs'

@"
using System.Reflection;
[assembly: AssemblyTitle("ReadingDesk")]
[assembly: AssemblyDescription("A lightweight Windows desktop reader for WeRead and local EPUB/TXT books.")]
[assembly: AssemblyProduct("ReadingDesk")]
[assembly: AssemblyCompany("ReadingDesk")]
[assembly: AssemblyCopyright("Copyright (c) 2026 ReadingDesk")]
[assembly: AssemblyInformationalVersion("$Version")]
[assembly: AssemblyFileVersion("$Version")]
[assembly: AssemblyVersion("$Version")]
"@ | Set-Content -LiteralPath $assembly -Encoding UTF8

$arguments = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    "/out:$exe", "/win32icon:$icon", "/win32manifest:$manifest", "/reference:$core", "/reference:$forms",
    '/reference:System.IO.Compression.dll', '/reference:System.IO.Compression.FileSystem.dll',
    "/resource:$core,Microsoft.Web.WebView2.Core.dll", "/resource:$forms,Microsoft.Web.WebView2.WinForms.dll",
    "/resource:$loader,WebView2Loader.dll", "/resource:$appearance,ReaderAppearance.js",
    $assembly,
    (Join-Path $PSScriptRoot 'Reader.cs'), (Join-Path $PSScriptRoot 'Books.cs'),
    (Join-Path $PSScriptRoot 'EpubLayout.cs'), (Join-Path $PSScriptRoot 'ReaderTheme.cs'),
    (Join-Path $PSScriptRoot 'ReaderFonts.cs'), (Join-Path $PSScriptRoot 'ReadingChrome.cs'),
    (Join-Path $PSScriptRoot 'ReadingStats.cs'))
$fontResources = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'assets/fonts') -File |
    Where-Object { $_.Name -match '\.(otf|ttf)\.gz$|-OFL\.txt$' }
foreach ($fontResource in $fontResources) {
    $arguments += "/resource:$($fontResource.FullName),Fonts.$($fontResource.Name)"
}
& $compiler @arguments
if ($LASTEXITCODE) { throw 'EXE build failed.' }

$file = New-Object System.IO.FileInfo($exe)
$hash = Get-Sha256 $exe
Write-Host ("Built:    {0}" -f $file.FullName)
Write-Host ("Version:  {0}" -f $Version)
Write-Host ("Size:     {0:N0} bytes" -f $file.Length)
Write-Host ("SHA256:   {0}" -f $hash)
