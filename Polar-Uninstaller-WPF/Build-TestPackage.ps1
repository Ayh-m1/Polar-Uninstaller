param(
    [string]$MakeNsis = (Join-Path ${env:ProgramFiles(x86)} 'NSIS/Bin/makensis.exe'),
    [string]$Wix = (Join-Path $env:USERPROFILE '.dotnet/tools/wix.exe'),
    [switch]$Release
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'PolarUninstallerWpf.csproj'
$props = Join-Path $PSScriptRoot 'Directory.Build.props'
$version = ([xml](Get-Content -LiteralPath $props -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'The project version must have three numeric components.' }
if (!(Test-Path -LiteralPath $MakeNsis -PathType Leaf)) { throw "NSIS not found: $MakeNsis" }
if (!(Test-Path -LiteralPath $Wix -PathType Leaf)) { throw "WiX not found: $Wix (install it with: dotnet tool install --global wix --version 5.0.2)" }

$buildId = [DateTime]::Now.ToString('yyyyMMdd-HHmmss-fff')
$output = if ($Release) { Join-Path $PSScriptRoot "Build/Releases/v$version" }
          else { Join-Path $PSScriptRoot "Build/TestBuilds/v$version/$buildId" }
$stage = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('polar-package-' + [guid]::NewGuid().ToString('N')))).FullName
$exe = Join-Path $stage 'PolarUninstaller.exe'
$setup = Join-Path $stage "PolarUninstaller-Setup-v$version.exe"
$msi = Join-Path $stage "PolarUninstaller-Setup-v$version.msi"
$msiLeaf = Split-Path -Leaf $msi
$sums = Join-Path $stage 'SHA256SUMS.txt'
$sumsLeaf = Split-Path -Leaf $sums
try {
    & dotnet publish $project -c Release -p:PublishProfile=WindowsSingleFile -o $stage
    if ($LASTEXITCODE -ne 0) { throw 'The single-file build failed.' }

    $installer = Join-Path $PSScriptRoot 'Installer-NSIS/PolarUninstaller.nsi'
    & $MakeNsis /V2 "/DVERSION=$version" "/DOUTFILE=$setup" "/DAPPEXE=$exe" $installer
    if ($LASTEXITCODE -ne 0) { throw 'The Setup build failed.' }

    $wixSource = Join-Path $PSScriptRoot 'Installer-WiX/PolarUninstaller.wxs'
    $wixIcon = Join-Path $PSScriptRoot 'Assets/Polar.ico'
    & $Wix build $wixSource -arch x64 "-d" "Version=$version" "-d" "SourceExe=$exe" "-d" "IconFile=$wixIcon" -o $msi
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $msi -PathType Leaf)) { throw 'The MSI build failed.' }

    $binaries = @(Get-Item -LiteralPath $exe, $setup, $msi)
    # MSI is built and copied for local installation, but published releases
    # ship only the standalone EXE and NSIS Setup. Keep SHA256SUMS aligned with
    # exactly the files attached to the GitHub release.
    $published = @(Get-Item -LiteralPath $exe, $setup)
    $handled = @{}
    foreach ($file in $binaries) {
        if ($file.Extension -ne '.msi' -and $file.VersionInfo.FileVersion -ne "$version.0") { throw "Invalid version: $($file.Name)" }
        $handled[$file.Name] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    $checksums = @(foreach ($file in $published) { "$($handled[$file.Name])  $($file.Name)" })
    if ($checksums.Count -ne $published.Count) { throw 'Published checksum list is incomplete.' }
    Set-Content -LiteralPath $sums -Value $checksums -Encoding ascii

    if ($Release -and (Test-Path -LiteralPath $output -PathType Container)) {
        $previous = @(Get-ChildItem -LiteralPath $output -File | Where-Object Name -in @(
            'PolarUninstaller.exe', "PolarUninstaller-Setup-v$version.exe",
            "PolarUninstaller-Setup-v$version.msi", 'SHA256SUMS.txt'))
        if ($previous.Count) {
            $backup = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot "Build/Backups/v$version-$buildId")
            Copy-Item -LiteralPath $previous.FullName -Destination $backup.FullName
        }
    }
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    Copy-Item -LiteralPath $exe, $setup, $msi, $sums -Destination $output -Force
    foreach ($file in $published) {
        $copied = Join-Path $output $file.Name
        $hash = (Get-FileHash -LiteralPath $copied -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($checksums -notcontains "$hash  $($file.Name)") { throw "Checksum mismatch: $copied" }
    }
    $msiCopy = Join-Path $output $msiLeaf
    if ((Get-FileHash -LiteralPath $msiCopy -Algorithm SHA256).Hash.ToLowerInvariant() -ne $handled[$msiLeaf]) { throw "Checksum mismatch: $msiCopy" }
    if (Select-String -LiteralPath (Join-Path $output $sumsLeaf) -SimpleMatch '.msi' -Quiet) { throw 'SHA256SUMS must not list the unpublished MSI.' }
    Get-ChildItem -LiteralPath $output -File | Select-Object FullName, Length
    Write-Output "Verified package: $output"
}
finally {
    foreach ($file in @($exe, $setup, $msi, $sums)) {
        if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
    }
    if (!(Get-ChildItem -LiteralPath $stage -Force)) { [IO.Directory]::Delete($stage) }
}
