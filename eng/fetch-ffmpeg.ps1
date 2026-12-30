<#
.SYNOPSIS
Fetches the pinned FFmpeg Windows build into the project-local .tools\ffmpeg folder.

.DESCRIPTION
The portable package bundles a fixed gyan.dev FFmpeg full build so every artifact
carries the exact same binaries. The SHA256 of the downloaded archive is pinned and
checked before it is extracted, then the SHA256 of both ffmpeg.exe and ffprobe.exe is
checked; either mismatch fails the script instead of publishing a different build.

The build is downloaded from the pinned URL when it is reachable. On air-gapped or
restricted machines pass -Source with an already extracted build directory, a .7z or
a .zip file; the two binary hashes are checked for every source (a local archive is
not required to be byte-identical to the pinned download).

The script is idempotent: an installed copy whose ffmpeg.exe and ffprobe.exe match
the pinned hashes is reused without touching the network. An explicit -Source takes
precedence over that fast path, so a supplied source is always inspected.

.PARAMETER Source
Local extracted build directory, .7z or .zip archive. Skips the download.

.PARAMETER DownloadUrl
Overrides the pinned download URL.

.PARAMETER Force
Reinstalls even when the installed copy already matches.

.PARAMETER KeepArchive
Keeps the downloaded archive under .tools\downloads.

.EXAMPLE
.\eng\fetch-ffmpeg.ps1

.EXAMPLE
.\eng\fetch-ffmpeg.ps1 -Source 'D:\Bak\PROLIB\ffmpeg-9.1-full_build'
#>
[CmdletBinding()]
param(
    [string] $Source,

    [string] $DownloadUrl,

    [switch] $Force,

    [switch] $KeepArchive,

    [int] $TimeoutSeconds = 900
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$FfmpegVersion = '9.1'
$FfmpegBuildName = "ffmpeg-$FfmpegVersion-full_build"
$DefaultDownloadUrl = "https://www.gyan.dev/ffmpeg/builds/packages/$FfmpegBuildName.7z"
$FfmpegArchiveSha256 = '1A86F2C8B51B4990AE9A0B0F8BD4F345F5C79389D293AC3FDA128A58EC507B16'
$FfmpegSha256 = '3AB4A9C404504EBFF6662D6A48661DB952F88EE7FB7D5949A711CAD7A763B2CF'
$FfprobeSha256 = 'FF181A5B52664AAE7A9F673C3A718440706B33511E8A3E38064FF4F21F1A7BED'
$SevenZipUrl = 'https://www.7-zip.org/a/7zr.exe'
# 7zr.exe 26.04; the URL is not versioned, so a 7-Zip release fails the hash gate
# and the constant must be refreshed deliberately.
$SevenZipSha256 = '256FECA8E274E5DA655E2A284FABAFD9F554365EB164862089DACD4E8276D282'
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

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

function Assert-PinnedHash {
    param(
        [Parameter(Mandatory = $true)][string] $Path,
        [Parameter(Mandatory = $true)][string] $Expected,
        [Parameter(Mandatory = $true)][string] $Name
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "$Name is missing: $Path"
    }

    $actual = Get-Sha256 -Path $Path
    if ($actual -ne $Expected) {
        throw "$Name SHA256 mismatch: expected $Expected, got $actual ($Path). Refusing to install a different build."
    }

    return $actual
}

function Find-SystemSevenZip {
    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $candidates.Add((Join-Path $env:ProgramFiles '7-Zip\7z.exe'))
    }

    $programFilesX86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if (-not [string]::IsNullOrWhiteSpace($programFilesX86)) {
        $candidates.Add((Join-Path $programFilesX86 '7-Zip\7z.exe'))
    }

    $command = Get-Command '7z.exe' -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        $candidates.Add($command.Source)
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }

    return $null
}

function Get-SevenZip {
    param([Parameter(Mandatory = $true)][string] $ToolsRoot)

    $systemSevenZip = Find-SystemSevenZip
    if ($null -ne $systemSevenZip) {
        Write-Host "using installed 7-Zip: $systemSevenZip"
        return $systemSevenZip
    }

    $sevenZipPath = Join-Path $ToolsRoot '7zip\7zr.exe'
    if (Test-Path -LiteralPath $sevenZipPath) {
        $existingHash = Get-Sha256 -Path $sevenZipPath
        if ($existingHash -eq $SevenZipSha256) {
            return $sevenZipPath
        }

        Write-Host "cached 7zr.exe does not match the pinned hash ($existingHash); fetching a fresh copy"
        Remove-Item -LiteralPath $sevenZipPath -Force
    }

    New-Item -ItemType Directory -Path (Split-Path -Parent $sevenZipPath) -Force | Out-Null
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Write-Host "downloading 7zr.exe from $SevenZipUrl"
    Invoke-WebRequest -Uri $SevenZipUrl -OutFile $sevenZipPath -UseBasicParsing -TimeoutSec $TimeoutSeconds
    [void] (Assert-PinnedHash -Path $sevenZipPath -Expected $SevenZipSha256 -Name '7zr.exe')
    return $sevenZipPath
}

function Expand-FfmpegArchive {
    param(
        [Parameter(Mandatory = $true)][string] $ArchivePath,
        [Parameter(Mandatory = $true)][string] $DestinationPath,
        [Parameter(Mandatory = $true)][string] $ToolsRoot
    )

    New-Item -ItemType Directory -Path $DestinationPath -Force | Out-Null
    if ($ArchivePath -like '*.zip') {
        Expand-Archive -LiteralPath $ArchivePath -DestinationPath $DestinationPath -Force
        return
    }

    $sevenZipPath = Get-SevenZip -ToolsRoot $ToolsRoot
    & $sevenZipPath x $ArchivePath "-o$DestinationPath" -y | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "7zr failed to extract $ArchivePath (exit code $LASTEXITCODE)"
    }
}

function Copy-BuildDirectory {
    param(
        [Parameter(Mandatory = $true)][string] $SourcePath,
        [Parameter(Mandatory = $true)][string] $DestinationPath
    )

    New-Item -ItemType Directory -Path $DestinationPath -Force | Out-Null
    Copy-Item -Path (Join-Path $SourcePath '*') -Destination $DestinationPath -Recurse -Force
}

function Find-FfmpegBinary {
    param([Parameter(Mandatory = $true)][string] $RootPath)

    $found = @(Get-ChildItem -LiteralPath $RootPath -Recurse -File -Filter 'ffmpeg.exe')
    if ($found.Count -ne 1) {
        throw "expected exactly one ffmpeg.exe under $RootPath, found $($found.Count)"
    }

    return $found[0].FullName
}

function Resolve-BuildRoot {
    param([Parameter(Mandatory = $true)][string] $FfmpegPath)

    # ...\<build>\bin\ffmpeg.exe -> the folder that holds bin, LICENSE and README.txt
    $binDirectory = Split-Path -Parent $FfmpegPath
    if ((Split-Path -Leaf $binDirectory) -ieq 'bin') {
        return (Split-Path -Parent $binDirectory)
    }

    return $binDirectory
}

$startPath = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($startPath)) {
    $startPath = (Get-Location).ProviderPath
}

$root = Get-RepositoryRoot -StartPath $startPath
$toolsRoot = Join-Path $root '.tools'
$installPath = Join-Path $toolsRoot 'ffmpeg'
$installedFfmpeg = Join-Path $installPath 'bin\ffmpeg.exe'
$installedFfprobe = Join-Path $installPath 'bin\ffprobe.exe'
$stagingPath = Join-Path $toolsRoot 'ffmpeg.staging'
$downloadPath = Join-Path $toolsRoot 'downloads'

Write-Section "fetch-ffmpeg $FfmpegVersion"

if (-not [string]::IsNullOrWhiteSpace($Source)) {
    Write-Host '-Source supplied; the installed copy is inspected and replaced from that source'
}
elseif (-not $Force -and (Test-Path -LiteralPath $installedFfmpeg) -and (Test-Path -LiteralPath $installedFfprobe)) {
    $installedHash = Get-Sha256 -Path $installedFfmpeg
    $installedProbeHash = Get-Sha256 -Path $installedFfprobe
    if ($installedHash -eq $FfmpegSha256 -and $installedProbeHash -eq $FfprobeSha256) {
        Write-Host "already installed and verified: $installPath"
        Write-Host "ffmpeg sha256:  $installedHash"
        Write-Host "ffprobe sha256: $installedProbeHash"
        exit 0
    }

    Write-Host "installed binaries do not match the pinned hashes (ffmpeg $installedHash, ffprobe $installedProbeHash); reinstalling"
}

if (Test-Path -LiteralPath $stagingPath) {
    Remove-Item -LiteralPath $stagingPath -Recurse -Force
}

$archivePath = $null
$archiveSha256 = $null
try {
    if (-not [string]::IsNullOrWhiteSpace($Source)) {
        $sourcePath = [System.IO.Path]::GetFullPath($Source)
        if (-not (Test-Path -LiteralPath $sourcePath)) {
            throw "source not found: $sourcePath"
        }

        if (Test-Path -LiteralPath $sourcePath -PathType Container) {
            Write-Host "copying local build: $sourcePath"
            Copy-BuildDirectory -SourcePath $sourcePath -DestinationPath $stagingPath
        }
        else {
            Write-Host "extracting local archive: $sourcePath"
            Expand-FfmpegArchive -ArchivePath $sourcePath -DestinationPath $stagingPath -ToolsRoot $toolsRoot
        }
    }
    else {
        $url = if ([string]::IsNullOrWhiteSpace($DownloadUrl)) { $DefaultDownloadUrl } else { $DownloadUrl }
        New-Item -ItemType Directory -Path $downloadPath -Force | Out-Null
        $archivePath = Join-Path $downloadPath (Split-Path -Leaf $url)

        if ($Force -or -not (Test-Path -LiteralPath $archivePath)) {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            Write-Host "downloading $url"
            Invoke-WebRequest -Uri $url -OutFile $archivePath -UseBasicParsing -TimeoutSec $TimeoutSeconds
        }
        else {
            Write-Host "reusing downloaded archive: $archivePath"
        }

        # Check the container before extracting it, so a truncated or replaced download
        # is rejected before 7-Zip writes anything into the staging directory.
        $archiveSha256 = Assert-PinnedHash -Path $archivePath -Expected $FfmpegArchiveSha256 -Name 'FFmpeg archive'
        Write-Host "verified archive sha256: $archiveSha256"

        Write-Host 'extracting archive'
        Expand-FfmpegArchive -ArchivePath $archivePath -DestinationPath $stagingPath -ToolsRoot $toolsRoot
    }

    $stagedFfmpeg = Find-FfmpegBinary -RootPath $stagingPath
    $sha256 = Assert-PinnedHash -Path $stagedFfmpeg -Expected $FfmpegSha256 -Name 'ffmpeg.exe'
    Write-Host "verified ffmpeg.exe sha256: $sha256"

    $buildRoot = Resolve-BuildRoot -FfmpegPath $stagedFfmpeg
    $stagedFfprobe = Join-Path (Join-Path $buildRoot 'bin') 'ffprobe.exe'
    if (-not (Test-Path -LiteralPath $stagedFfprobe)) {
        throw "ffprobe.exe is missing next to $stagedFfmpeg"
    }

    $ffprobeSha256 = Assert-PinnedHash -Path $stagedFfprobe -Expected $FfprobeSha256 -Name 'ffprobe.exe'
    Write-Host "verified ffprobe.exe sha256: $ffprobeSha256"

    if (Test-Path -LiteralPath $installPath) {
        Remove-Item -LiteralPath $installPath -Recurse -Force
    }

    Move-Item -LiteralPath $buildRoot -Destination $installPath

    $sourceKind = if ([string]::IsNullOrWhiteSpace($Source)) { 'download' } else { 'local' }
    $sourceDetail = if ([string]::IsNullOrWhiteSpace($Source)) {
        if ([string]::IsNullOrWhiteSpace($DownloadUrl)) { $DefaultDownloadUrl } else { $DownloadUrl }
    }
    else {
        'local copy (path omitted)'
    }

    $metadata = [ordered]@{
        version = $FfmpegVersion
        build = $FfmpegBuildName
        publisher = 'gyan.dev'
        license = 'GPL-3.0'
        sourceKind = $sourceKind
        source = $sourceDetail
        archiveSha256 = $archiveSha256
        ffmpegSha256 = $sha256
        ffprobeSha256 = $ffprobeSha256
        fetchedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }

    $metadataPath = Join-Path $installPath 'source.json'
    [System.IO.File]::WriteAllText($metadataPath, ($metadata | ConvertTo-Json), $Utf8NoBom)

    Write-Section 'installed'
    Write-Host "build:   $FfmpegBuildName"
    Write-Host "path:    $installPath"
    Write-Host "sha256:  $sha256"
    Write-Host "ffprobe: $ffprobeSha256"
    exit 0
}
finally {
    if (Test-Path -LiteralPath $stagingPath) {
        Remove-Item -LiteralPath $stagingPath -Recurse -Force -ErrorAction SilentlyContinue
    }

    if ($null -ne $archivePath -and -not $KeepArchive -and (Test-Path -LiteralPath $archivePath)) {
        Remove-Item -LiteralPath $archivePath -Force -ErrorAction SilentlyContinue
    }
}
