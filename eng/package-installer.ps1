<#
.SYNOPSIS
Builds the ffMeowpeg installer from the portable publish directory.

.DESCRIPTION
Compiles packaging\ffMeowpeg.iss with the project-local Inno Setup compiler
(.tools\inno\ISCC.exe, installed by eng\fetch-inno-setup.ps1) and writes
artifacts\ffMeowpeg-<version>-win-x64-setup.exe.

The payload is the output of eng\package-portable.ps1:
artifacts\ffMeowpeg-<version>-win-x64-portable\. Pass -PublishDir to build from a
different directory, for example an older artifact or a hand-staged publish.

Before compiling, the script checks the payload for the files the installer and the
application need (ffMeowpeg.exe, ffmpeg.exe, ffprobe.exe, resources.pri, the runtime
brand icon Assets\Branding\app.ico and the FFmpeg license/version files) and refuses
PDBs. The setup/wizard icon comes from src\FfMeowpeg.App\Assets\Branding\app.ico, the
same multi-size icon the exe embeds. The ffMeowpeg.exe FileVersion must match the
version being packaged, so a setup cannot silently be labelled with a different
release than the binaries inside it.

The version comes from src\FfMeowpeg.App\FfMeowpeg.App.csproj unless -Version is
passed; no version is duplicated in the script or in the .iss file.

.EXAMPLE
.\eng\package-installer.ps1

.EXAMPLE
.\eng\package-installer.ps1 -Version 0.2.0

.EXAMPLE
.\eng\package-installer.ps1 -PublishDir 'D:\Bak\ffMeowpeg-0.1.0-win-x64-portable'
#>
[CmdletBinding()]
param(
    [string] $Version,

    [string] $PublishDir,

    [string] $InnoSetupDir,

    [string] $OutputDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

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

function Get-CsprojVersion {
    param([Parameter(Mandatory = $true)][string] $CsprojPath)

    $text = [System.IO.File]::ReadAllText($CsprojPath)
    $match = [regex]::Match($text, '<Version>\s*([^<]+?)\s*</Version>')
    if (-not $match.Success) {
        throw "no <Version> element in $CsprojPath; pass -Version explicitly"
    }

    return $match.Groups[1].Value
}

function Get-FileVersionString {
    param([Parameter(Mandatory = $true)][string] $Value)

    $match = [regex]::Match($Value, '^(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?')
    if (-not $match.Success) {
        throw "Version '$Value' does not start with a numeric major.minor.build prefix"
    }

    $parts = @($match.Groups[1].Value, $match.Groups[2].Value, $match.Groups[3].Value)
    $parts += if ($match.Groups[4].Success) { $match.Groups[4].Value } else { '0' }
    return ($parts -join '.')
}

function Assert-PayloadFile {
    param(
        [Parameter(Mandatory = $true)][string] $PayloadDirectory,
        [Parameter(Mandatory = $true)][string] $FileName,
        [Parameter(Mandatory = $true)][string] $Description
    )

    $path = Join-Path $PayloadDirectory $FileName
    if (-not (Test-Path -LiteralPath $path)) {
        throw "payload is missing $Description ($FileName); publish output: $PayloadDirectory"
    }

    return $path
}

function Assert-NoDebugSymbols {
    param([Parameter(Mandatory = $true)][string] $PayloadDirectory)

    $symbols = @(Get-ChildItem -LiteralPath $PayloadDirectory -Recurse -File -Filter '*.pdb')
    if ($symbols.Count -gt 0) {
        $paths = @($symbols | ForEach-Object { $_.FullName }) -join ', '
        throw "payload contains debug symbols (build-machine paths leak through PDBs): $paths"
    }

    Write-Host 'debug symbols: none'
}

$startPath = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($startPath)) {
    $startPath = (Get-Location).ProviderPath
}

$sourceRoot = Split-Path -Parent ([System.IO.Path]::GetFullPath($startPath))
$repoRoot = Get-RepositoryRoot -StartPath $startPath
$artifactsRoot = Join-Path $repoRoot 'artifacts'
$appProject = Join-Path $sourceRoot 'src\FfMeowpeg.App\FfMeowpeg.App.csproj'
$issPath = Join-Path $sourceRoot 'packaging\ffMeowpeg.iss'

if ([string]::IsNullOrWhiteSpace($InnoSetupDir)) {
    $InnoSetupDir = Join-Path $repoRoot '.tools\inno'
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = $artifactsRoot
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = Get-CsprojVersion -CsprojPath $appProject
}

$fileVersion = Get-FileVersionString -Value $Version
$setupBaseName = "ffMeowpeg-$Version-win-x64-setup"
$setupPath = Join-Path $OutputDir "$setupBaseName.exe"
$isccPath = Join-Path $InnoSetupDir 'ISCC.exe'

if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    $payloadDirectory = Join-Path $artifactsRoot "ffMeowpeg-$Version-win-x64-portable"
}
else {
    if (-not (Test-Path -LiteralPath $PublishDir)) {
        throw "publish directory not found: $PublishDir"
    }

    $payloadDirectory = (Resolve-Path -LiteralPath $PublishDir).Path
}

Write-Section "package-installer $Version"
Write-Host "source:      $sourceRoot"
Write-Host "payload:     $payloadDirectory"
Write-Host "output:      $setupPath"
Write-Host "file version: $fileVersion"

$brandIconPath = Join-Path $sourceRoot 'src\FfMeowpeg.App\Assets\Branding\app.ico'

if (-not (Test-Path -LiteralPath $payloadDirectory)) {
    throw "publish directory not found: $payloadDirectory; run eng\package-portable.ps1 first or pass -PublishDir"
}

if (-not (Test-Path -LiteralPath $isccPath)) {
    throw "Inno Setup compiler not found: $isccPath; run eng\fetch-inno-setup.ps1 first"
}

if (-not (Test-Path -LiteralPath $issPath)) {
    throw "installer script not found: $issPath"
}

if (-not (Test-Path -LiteralPath $brandIconPath)) {
    throw "brand icon not found: $brandIconPath; regenerate it with python src\FfMeowpeg.App\Assets\Branding\make-app-ico.py"
}

Write-Section 'validate payload'
$appExe = Assert-PayloadFile -PayloadDirectory $payloadDirectory -FileName 'ffMeowpeg.exe' -Description 'the application executable'
[void] (Assert-PayloadFile -PayloadDirectory $payloadDirectory -FileName 'ffmpeg.exe' -Description 'the bundled ffmpeg executable')
[void] (Assert-PayloadFile -PayloadDirectory $payloadDirectory -FileName 'ffprobe.exe' -Description 'the bundled ffprobe executable')
[void] (Assert-PayloadFile -PayloadDirectory $payloadDirectory -FileName 'resources.pri' -Description 'compiled XAML resources')
[void] (Assert-PayloadFile -PayloadDirectory $payloadDirectory -FileName 'ffmpeg-LICENSE.txt' -Description 'the FFmpeg license')
[void] (Assert-PayloadFile -PayloadDirectory $payloadDirectory -FileName 'ffmpeg-version.txt' -Description 'the FFmpeg version file')
[void] (Assert-PayloadFile -PayloadDirectory $payloadDirectory -FileName 'LICENSE' -Description 'the ffMeowpeg license')
[void] (Assert-PayloadFile -PayloadDirectory $payloadDirectory -FileName 'Assets\Branding\app.ico' -Description 'the runtime brand icon')

$payloadFileVersion = (Get-Item -LiteralPath $appExe).VersionInfo.FileVersion.Trim()
if ($payloadFileVersion -ne $fileVersion) {
    throw "payload ffMeowpeg.exe FileVersion is $payloadFileVersion but the installer would be version $fileVersion; rebuild the payload with -Version $Version"
}

Write-Host "ffMeowpeg.exe FileVersion: $payloadFileVersion"
Assert-NoDebugSymbols -PayloadDirectory $payloadDirectory

New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

# Compile into staging and only replace the published setup after ISCC succeeded,
# so a failed run leaves the previous installer untouched.
$stagingDirectory = Join-Path $artifactsRoot '.staging\installer'
if (Test-Path -LiteralPath $stagingDirectory) {
    Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
}

New-Item -ItemType Directory -Path $stagingDirectory -Force | Out-Null

Write-Section 'compile'
$isccArguments = @(
    '/Qp',
    "/DMyAppVersion=$Version",
    "/DMyFileVersion=$fileVersion",
    "/DPayloadDir=$payloadDirectory",
    "/DBrandIconFile=$brandIconPath",
    "/O$stagingDirectory",
    "/F$setupBaseName",
    $issPath
)

Write-Host "ISCC: $isccPath"
& $isccPath @isccArguments
if ($LASTEXITCODE -ne 0) {
    throw "ISCC failed with exit code $LASTEXITCODE"
}

$stagedSetupPath = Join-Path $stagingDirectory "$setupBaseName.exe"
if (-not (Test-Path -LiteralPath $stagedSetupPath)) {
    throw "ISCC reported success but $stagedSetupPath does not exist"
}

Move-Item -LiteralPath $stagedSetupPath -Destination $setupPath -Force
Remove-Item -LiteralPath $stagingDirectory -Recurse -Force

$setupFile = Get-Item -LiteralPath $setupPath
$setupSha256 = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash
$setupVersionInfo = $setupFile.VersionInfo
$signature = Get-AuthenticodeSignature -LiteralPath $setupPath

Write-Section 'summary'
Write-Host "setup:      $setupPath"
Write-Host "size:       $([math]::Round($setupFile.Length / 1MB, 1)) MB ($($setupFile.Length) bytes)"
Write-Host "sha256:     $setupSha256"
Write-Host "version:    $($setupVersionInfo.FileVersion.Trim())"
Write-Host "signature:  $($signature.Status) (no code-signing certificate is configured)"
Write-Host 'done'
