param(
    [string]$PublishDirectory = 'artifacts/release',
    [switch]$RequireSetup
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot
$publish = (Resolve-Path -LiteralPath $PublishDirectory).Path
$version = (Get-Content -Raw (Join-Path $repoRoot 'package.json') | ConvertFrom-Json).version

function Get-PeImportedDllNames {
    param([Parameter(Mandatory = $true)][string]$Path)
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -lt 0x100 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
        throw "$Path is not a valid PE executable."
    }
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($peOffset -lt 0 -or ($peOffset + 24) -gt $bytes.Length -or [BitConverter]::ToUInt32($bytes, $peOffset) -ne 0x00004550) {
        throw "$Path is not a valid PE executable."
    }
    $numberOfSections = [BitConverter]::ToUInt16($bytes, $peOffset + 6)
    $optionalHeaderSize = [BitConverter]::ToUInt16($bytes, $peOffset + 20)
    $optionalHeader = $peOffset + 24
    $magic = [BitConverter]::ToUInt16($bytes, $optionalHeader)
    if ($magic -eq 0x20B) {
        $directories = $optionalHeader + 112
    } elseif ($magic -eq 0x10B) {
        $directories = $optionalHeader + 96
    } else {
        throw "$Path has an unsupported PE optional header."
    }
    $sectionTable = $optionalHeader + $optionalHeaderSize
    $sections = @()
    for ($i = 0; $i -lt $numberOfSections; $i++) {
        $entry = $sectionTable + ($i * 40)
        if (($entry + 40) -gt $bytes.Length) { throw "$Path has a truncated section table." }
        $virtualSize = [BitConverter]::ToUInt32($bytes, $entry + 8)
        $virtualAddress = [BitConverter]::ToUInt32($bytes, $entry + 12)
        $rawSize = [BitConverter]::ToUInt32($bytes, $entry + 16)
        $rawPointer = [BitConverter]::ToUInt32($bytes, $entry + 20)
        $sections += [pscustomobject]@{
            VirtualAddress = $virtualAddress
            VirtualSize = [Math]::Max($virtualSize, $rawSize)
            PointerToRawData = $rawPointer
            SizeOfRawData = $rawSize
        }
    }
    $rvaToOffset = {
        param([uint32]$Rva)
        foreach ($section in $sections) {
            if ($Rva -ge $section.VirtualAddress -and $Rva -lt ($section.VirtualAddress + $section.VirtualSize)) {
                $delta = $Rva - $section.VirtualAddress
                if ($delta -ge $section.SizeOfRawData) { return -1 }
                return [int]($section.PointerToRawData + $delta)
            }
        }
        return -1
    }
    $importRva = [BitConverter]::ToUInt32($bytes, $directories + 8)
    if ($importRva -eq 0) { return @() }
    $descriptor = & $rvaToOffset $importRva
    if ($descriptor -lt 0) { return @() }
    $names = New-Object System.Collections.Generic.List[string]
    while (($descriptor + 20) -le $bytes.Length) {
        $nameRva = [BitConverter]::ToUInt32($bytes, $descriptor + 12)
        if ($nameRva -eq 0) { break }
        $nameOffset = & $rvaToOffset $nameRva
        if ($nameOffset -lt 0) { throw "$Path has an invalid import directory." }
        $end = $nameOffset
        while ($end -lt $bytes.Length -and $bytes[$end] -ne 0) { $end++ }
        $names.Add([Text.Encoding]::ASCII.GetString($bytes, $nameOffset, $end - $nameOffset))
        $descriptor += 20
    }
    return $names.ToArray()
}

$exe = Get-Item -LiteralPath (Join-Path $publish 'PolarUninstaller.exe')
if ($exe.Length -lt 1MB) { throw 'The standalone EXE is unexpectedly small.' }
if ($exe.VersionInfo.FileVersion -ne $version -and $exe.VersionInfo.ProductVersion -ne $version) {
    throw "The EXE version ($($exe.VersionInfo.FileVersion)) does not match package.json ($version)."
}
foreach ($dll in @(Get-PeImportedDllNames -Path $exe.FullName)) {
    if ($dll -match '^WebView2Loader\.dll$') {
        throw 'PolarUninstaller.exe is not standalone: it imports WebView2Loader.dll. Build releases with the MSVC Rust toolchain so WebView2Loader is linked statically.'
    }
    if ($dll -match '^(api|ext)-ms-win-') { continue }
    if (!(Test-Path -LiteralPath (Join-Path $env:SystemRoot "System32\$dll"))) {
        throw "PolarUninstaller.exe is not standalone: it imports $dll, which is not shipped with Windows. Build releases with the MSVC Rust toolchain."
    }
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
