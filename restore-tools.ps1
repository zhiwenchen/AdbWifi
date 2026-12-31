# Restore the unmodified Windows x64 distributions outside the source tree tracked by Git.
$ErrorActionPreference = 'Stop'
$cache = Join-Path $PSScriptRoot 'artifacts'
$tools = Join-Path $PSScriptRoot 'AdbWifi.App\Tools'

function Restore-ScrcpyPackage([string]$Version, [string]$Folder, [string]$Sha256) {
    $destination = Join-Path $tools $Folder
    if (!(Test-Path -LiteralPath $destination)) {
        Install-ScrcpyArchive $Version $destination $Sha256
    }
    # The 3.3.4 Windows archive omits the upstream license.
    $license = Join-Path $destination 'LICENSE.txt'
    if ($Version -eq '3.3.4' -and !(Test-Path -LiteralPath $license)) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'licenses\scrcpy-3.3.4.txt') -Destination $license
    }
    foreach ($required in 'scrcpy.exe', 'scrcpy-server', 'adb.exe', 'LICENSE.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $destination $required) -PathType Leaf)) {
            throw "Incomplete $destination. Move the existing directory aside and run restore-tools.ps1 again."
        }
    }
}

function Install-ScrcpyArchive([string]$Version, [string]$destination, [string]$Sha256) {
    $name = "scrcpy-win64-v$Version"
    $zip = Join-Path $cache "$name.zip"
    New-Item -ItemType Directory -Path $cache, $tools -Force | Out-Null
    if (!(Test-Path -LiteralPath $zip)) {
        $url = "https://github.com/Genymobile/scrcpy/releases/download/v$Version/$name.zip"
        Write-Host "Downloading $name"
        $download = Join-Path $cache ([guid]::NewGuid().ToString() + '.partial')
        Invoke-WebRequest -Uri $url -OutFile $download -UseBasicParsing
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $Sha256) {
            throw "Invalid SHA-256 for $name"
        }
        Move-Item -LiteralPath $download -Destination $zip
    }
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $Sha256) {
        throw "Invalid SHA-256 for cached archive $zip. Move it aside and try again."
    }
    $stage = Join-Path $cache ([guid]::NewGuid().ToString())
    Expand-Archive -LiteralPath $zip -DestinationPath $stage
    Move-Item -LiteralPath (Join-Path $stage $name) -Destination $destination
}

Restore-ScrcpyPackage '5.0.1' 'scrcpy' 'B12A2C4EE8BE317422451FC7DCF8EE20A71B5EA7EF9AD73DDD825A25316227A5'
Restore-ScrcpyPackage '3.3.4' 'scrcpy-record' 'D8A155B7C180B7CA4CDADD40712B8750B63F3AAB48CB5B8A2A39AC2D0D4C5D38'
