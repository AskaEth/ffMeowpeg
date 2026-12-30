<#
.SYNOPSIS
Installs the pinned Inno Setup 6 compiler into the project-local .tools\inno folder.

.DESCRIPTION
The installer package is built with a fixed Inno Setup release so rebuilds on the
build server do not depend on whatever version happens to be on PATH. The exact
installer is pinned by version, size and SHA256; the hash also appears in the
official .issig signature file published next to the release.

GitHub release downloads are blocked on some networks (the build server included),
so when the official URL fails the script retries the same immutable release
through public mirrors. The mirrors are only transport: every byte is checked
against the pinned SHA256 before the installer runs, so a mirror cannot substitute
a different build.

The compiler is installed silently to .tools\inno (never to Program Files) with
/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOICONS. Re-running the script is a
fast no-op when .tools\inno already contains the pinned version.

.PARAMETER DownloadUrl
Overrides the pinned official download URL. The SHA256 check still applies.

.PARAMETER Force
Reinstalls even when .tools\inno already contains the pinned version.

.PARAMETER KeepArchive
Keeps the downloaded installer under .tools\downloads.

.EXAMPLE
.\eng\fetch-inno-setup.ps1

.EXAMPLE
.\eng\fetch-inno-setup.ps1 -Force -KeepArchive
#>
[CmdletBinding()]
param(
    [string] $DownloadUrl,

    [switch] $Force,

    [switch] $KeepArchive,

    [int] $TimeoutSeconds = 900
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$InnoVersion = '6.7.4'
$InstallerFileName = "innosetup-$InnoVersion.exe"
$OfficialDownloadUrl = "https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/$InstallerFileName"
$InstallerSize = 10604576
# Published as file-hash in innosetup-6.7.4.exe.issig on files.jrsoftware.org.
$InstallerSha256 = 'A549929319F9120716677C685535CA4671E4B937B5FDC87E2585F32D8EB30E8C'
# Transport fallbacks for networks where github.com is unreachable. Every response
# is verified against $InstallerSha256, so these hosts are not a trust anchor.
$MirrorUrlTemplates = @(
    "https://ghfast.top/$OfficialDownloadUrl",
    "https://gh-proxy.com/$OfficialDownloadUrl",
    "https://ghproxy.net/$OfficialDownloadUrl"
)

function Write-Section {
    param([Parameter(Mandatory = $true)][string] $Text)

    Write-Host ''
    Write-Host "=== $Text ==="
}

function Get-RepositoryRoot {
    param([Parameter(Mandatory = $true)][string] $StartPath)

    $commonDir = & git -C $StartPath rev-parse --git-common-dir 2>$null
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($commonDir)) {
        $resolved = $commonDir.Trim()
        if (-not [System.IO.Path]::IsPathRooted($resolved)) {
            $resolved = Join-Path $StartPath $resolved
        }

        return (Split-Path -Parent ([System.IO.Path]::GetFullPath($resolved)))
    }

    return (Split-Path -Parent ([System.IO.Path]::GetFullPath($StartPath)))
}

function Get-Sha256 {
    param([Parameter(Mandatory = $true)][string] $Path)

    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Test-PinnedInstaller {
    param([Parameter(Mandatory = $true)][string] $Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $false
    }

    $file = Get-Item -LiteralPath $Path
    if ($file.Length -ne $InstallerSize) {
        return $false
    }

    return ((Get-Sha256 -Path $Path) -eq $InstallerSha256)
}

function Get-InnoInstaller {
    param(
        [Parameter(Mandatory = $true)][string] $Destination,
        [Parameter(Mandatory = $true)][string[]] $Urls,
        [Parameter(Mandatory = $true)][int] $Timeout
    )

    if (Test-PinnedInstaller -Path $Destination) {
        Write-Host "using cached installer: $Destination"
        return
    }

    $curl = Get-Command 'curl.exe' -ErrorAction SilentlyContinue
    foreach ($url in $Urls) {
        if (-not [string]::IsNullOrWhiteSpace($url)) {
            Write-Host "downloading: $url"
        }
        else {
            continue
        }

        $downloadSucceeded = $false
        if ($null -ne $curl) {
            & $curl.Source -sS -L --fail -C - --retry 3 --retry-all-errors --connect-timeout 15 --max-time $Timeout -o $Destination $url
            $downloadSucceeded = ($LASTEXITCODE -eq 0)
        }
        else {
            Invoke-WebRequest -Uri $url -OutFile $Destination -UseBasicParsing -TimeoutSec $Timeout
            $downloadSucceeded = True
        }

        if ($downloadSucceeded -and (Test-PinnedInstaller -Path $Destination)) {
            Write-Host "verified: $Destination"
            return
        }

        Write-Host "rejected (download failed or hash/size mismatch): $url"
        if (Test-Path -LiteralPath $Destination) {
            Remove-Item -LiteralPath $Destination -Force
        }
    }

    throw "could not download a verified Inno Setup $InnoVersion installer; expected SHA256 $InstallerSha256"
}

function Get-InstalledInnoVersion {
    param([Parameter(Mandatory = $true)][string] $InnoDirectory)

    $uninstaller = Join-Path $InnoDirectory 'unins000.exe'
    if (-not (Test-Path -LiteralPath $uninstaller)) {
        return $null
    }

    return (Get-Item -LiteralPath $uninstaller).VersionInfo.ProductVersion.Trim()
}

$startPath = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($startPath)) {
    $startPath = (Get-Location).ProviderPath
}

$repoRoot = Get-RepositoryRoot -StartPath $startPath
$innoDirectory = Join-Path $repoRoot '.tools\inno'
$downloadsDirectory = Join-Path $repoRoot '.tools\downloads'
$isccPath = Join-Path $innoDirectory 'ISCC.exe'
$installerPath = Join-Path $downloadsDirectory $InstallerFileName

Write-Section "fetch-inno-setup $InnoVersion"
Write-Host "install dir: $innoDirectory"

$installedVersion = Get-InstalledInnoVersion -InnoDirectory $innoDirectory
if (-not $Force -and $installedVersion -eq $InnoVersion -and (Test-Path -LiteralPath $isccPath)) {
    Write-Host "already installed: $isccPath"
    Write-Host 'done (use -Force to reinstall)'
    return
}

$urls = if ([string]::IsNullOrWhiteSpace($DownloadUrl)) {
    @($OfficialDownloadUrl) + $MirrorUrlTemplates
}
else {
    @($DownloadUrl)
}

New-Item -ItemType Directory -Path $downloadsDirectory -Force | Out-Null
Get-InnoInstaller -Destination $installerPath -Urls $urls -Timeout $TimeoutSeconds

Write-Section 'install'
$installerArguments = @(
    '/VERYSILENT',
    '/SUPPRESSMSGBOXES',
    '/NORESTART',
    '/SP-',
    '/NOICONS',
    "/DIR=`"$innoDirectory`""
)

$process = Start-Process -FilePath $installerPath -ArgumentList $installerArguments -Wait -PassThru
if ($process.ExitCode -ne 0) {
    throw "Inno Setup installer failed with exit code $($process.ExitCode)"
}

$deadline = (Get-Date).AddSeconds(60)
while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $isccPath)) {
    Start-Sleep -Milliseconds 500
}

if (-not (Test-Path -LiteralPath $isccPath)) {
    throw "ISCC.exe was not installed under $innoDirectory"
}

if (-not $KeepArchive) {
    Remove-Item -LiteralPath $installerPath -Force
}

Write-Section 'summary'
Write-Host "version:    $((Get-InstalledInnoVersion -InnoDirectory $innoDirectory))"
Write-Host "ISCC:       $isccPath"
Write-Host "installer:  SHA256 $InstallerSha256"
Write-Host 'done'
