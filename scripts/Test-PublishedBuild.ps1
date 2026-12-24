param(
    [string]$PublishDirectory = 'artifacts/release',
    [switch]$RequireSetup
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot
$publish = (Resolve-Path -LiteralPath $PublishDirectory).Path
$version = (Get-Content -Raw (Join-Path $repoRoot 'package.json') | ConvertFrom-Json).version

$exe = Get-Item -LiteralPath (Join-Path $publish 'PolarUninstaller.exe')
if ($exe.Length -lt 1MB) { throw 'The standalone EXE is unexpectedly small.' }
if ($exe.VersionInfo.FileVersion -ne $version -and $exe.VersionInfo.ProductVersion -ne $version) {
    throw "The EXE version ($($exe.VersionInfo.FileVersion)) does not match package.json ($version)."
}
$releaseFiles = @($exe)

$setupPath = Join-Path $publish "PolarUninstaller-Setup-v$version.exe"
if ($RequireSetup -or (Test-Path -LiteralPath $setupPath)) {
    if (!(Test-Path -LiteralPath $setupPath)) { throw "Setup was not found at $setupPath." }
    $setup = Get-Item -LiteralPath $setupPath
    if ($setup.Length -lt 1MB) { throw 'The Setup file is unexpectedly small.' }
    $releaseFiles += $setup
}

$checksums = foreach ($file in $releaseFiles) {
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($file.Name)"
}
$checksums | Set-Content (Join-Path $publish 'SHA256SUMS.txt') -Encoding ascii
Write-Output "Verified PolarUninstaller.exe v$version ($($exe.Length) bytes) and release files; wrote SHA256SUMS.txt."
