<#
.SYNOPSIS
Builds the portable ffMeowpeg package: self-contained, unpackaged, win-x64.

.DESCRIPTION
Publishes src\FfMeowpeg.App for win-x64 with the self-contained .NET runtime and
the self-contained Windows App SDK runtime, stages the pinned FFmpeg binaries next
to ffMeowpeg.exe, verifies the result, then zips it as
artifacts\ffMeowpeg-<version>-win-x64-portable.zip.

Windows App SDK ships one MUI resource folder per UI language (<culture>\*.mui).
WinUI resolves them only at the application root, so the packaging step keeps
zh-CN, zh-TW and en-us and deletes the other culture folders when they contain
nothing but *.mui files. Verify then fails if a culture folder outside that
whitelist remains, if a kept folder is missing, or if the root grows past 400
files.

The version comes from the App project file unless -Version is passed. -Version also
drives FileVersion and InformationalVersion so the folder, zip and file metadata
never disagree. The FFmpeg build is fetched by eng\fetch-ffmpeg.ps1 (pinned version
and SHA256 for both ffmpeg.exe and ffprobe.exe) unless -SkipFfmpegFetch is set;
-FfmpegSource forwards a local build directory or archive to that script for
offline machines.

The publish goes to artifacts\.staging first and only replaces the previous package
after every check and the zip succeeded, so a failed run never destroys the payload
the installer task reuses. Debug symbols are disabled, and the script refuses to zip
a payload that still contains *.pdb files.

.EXAMPLE
.\eng\package-portable.ps1

.EXAMPLE
.\eng\package-portable.ps1 -FfmpegSource 'D:\Bak\PROLIB\ffmpeg-9.1-full_build' -LaunchProbe
#>
[CmdletBinding()]
param(
    [string] $Version,

    [string] $FfmpegSource,

    [switch] $SkipFfmpegFetch,

    [switch] $NoZip,

    [switch] $LaunchProbe
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression.FileSystem

$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

# Windows App SDK ships one <culture>\*.mui folder per UI language. WinUI looks
# them up at <app>\<culture>\*.mui and cannot load them from a subdirectory, so
# the payload can only shrink by keeping the supported languages and deleting
# the rest after publish. Names are compared case-insensitively; add a language
# here (and to SatelliteResourceLanguages in the App project) to ship it.
$CultureDirectoryPattern = '^[a-zA-Z]{2,3}(-[a-zA-Z0-9]{2,8})+$'
$KeptCultureNames = @('zh-CN', 'zh-TW', 'en-us')
$MaxRootFileCount = 400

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

function Get-FfmpegMetadata {
    param([Parameter(Mandatory = $true)][string] $MetadataPath)

    if (-not (Test-Path -LiteralPath $MetadataPath)) {
        return $null
    }

    return ([System.IO.File]::ReadAllText($MetadataPath) | ConvertFrom-Json)
}

function Invoke-NativeChecked {
    param(
        [Parameter(Mandatory = $true)][string] $FilePath,
        [string[]] $ArgumentList = @(),
        [Parameter(Mandatory = $true)][string] $Description
    )

    $output = & $FilePath @ArgumentList 2>&1 | ForEach-Object { $_.ToString() }
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "$Description failed with exit code $exitCode`n$($output -join "`n")"
    }

    return ($output -join "`n")
}

function Assert-PackageFile {
    param(
        [Parameter(Mandatory = $true)][string] $PackageDirectory,
        [Parameter(Mandatory = $true)][string] $FileName,
        [Parameter(Mandatory = $true)][string] $Description
    )

    $path = Join-Path $PackageDirectory $FileName
    if (-not (Test-Path -LiteralPath $path)) {
        throw "package is missing $Description ($FileName); publish output: $PackageDirectory"
    }

    return $path
}

function Assert-PackagePattern {
    param(
        [Parameter(Mandatory = $true)][string] $PackageDirectory,
        [Parameter(Mandatory = $true)][string] $Pattern,
        [Parameter(Mandatory = $true)][string] $Description
    )

    $found = @(Get-ChildItem -LiteralPath $PackageDirectory -Filter $Pattern -File)
    if ($found.Count -eq 0) {
        throw "package is missing $Description (pattern '$Pattern'); publish output: $PackageDirectory"
    }

    return $found
}

function Assert-NoDebugSymbols {
    param([Parameter(Mandatory = $true)][string] $PackageDirectory)

    $symbols = @(Get-ChildItem -LiteralPath $PackageDirectory -Recurse -File -Filter '*.pdb')
    if ($symbols.Count -gt 0) {
        $paths = @($symbols | ForEach-Object { $_.FullName }) -join ', '
        throw "package contains debug symbols (build-machine paths leak through PDBs): $paths"
    }

    Write-Host 'debug symbols: none'
}

function Test-MuiOnlyDirectory {
    param([Parameter(Mandatory = $true)][System.IO.DirectoryInfo] $Directory)

    if (($Directory.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        return $false
    }

    $entries = @(Get-ChildItem -LiteralPath $Directory.FullName -Force)
    if ($entries.Count -eq 0) {
        return $false
    }

    foreach ($entry in $entries) {
        if ($entry.PSIsContainer -or $entry.Extension -ne '.mui') {
            return $false
        }
    }

    return $true
}

function Remove-UnusedCultureDirectories {
    param(
        [Parameter(Mandatory = $true)][string] $PackageDirectory,
        [Parameter(Mandatory = $true)][string] $CulturePattern,
        [Parameter(Mandatory = $true)][string[]] $Keep
    )

    $beforeFiles = @(Get-ChildItem -LiteralPath $PackageDirectory -Recurse -File)
    $beforeBytes = [int64] ($beforeFiles | Measure-Object -Property Length -Sum).Sum
    $beforeDirectories = @(Get-ChildItem -LiteralPath $PackageDirectory -Directory).Count

    $removedNames = New-Object System.Collections.Generic.List[string]
    $keptNames = New-Object System.Collections.Generic.List[string]
    $skippedNames = New-Object System.Collections.Generic.List[string]
    $removedFiles = 0
    $removedBytes = [int64] 0

    $cultureDirectories = @(Get-ChildItem -LiteralPath $PackageDirectory -Directory | Where-Object { $_.Name -match $CulturePattern })
    foreach ($directory in $cultureDirectories) {
        # Only drop directories whose entire content is *.mui; anything else is
        # reported and left alone, and verify later fails on the leftovers.
        if (-not (Test-MuiOnlyDirectory -Directory $directory)) {
            $skippedNames.Add($directory.Name)
            continue
        }

        if ($Keep -contains $directory.Name) {
            $keptNames.Add($directory.Name)
            continue
        }

        $files = @(Get-ChildItem -LiteralPath $directory.FullName -File)
        $removedFiles += $files.Count
        $removedBytes += [int64] ($files | Measure-Object -Property Length -Sum).Sum
        Remove-Item -LiteralPath $directory.FullName -Recurse -Force
        $removedNames.Add($directory.Name)
    }

    $afterFiles = @(Get-ChildItem -LiteralPath $PackageDirectory -Recurse -File)
    $afterBytes = [int64] ($afterFiles | Measure-Object -Property Length -Sum).Sum
    $afterDirectories = @(Get-ChildItem -LiteralPath $PackageDirectory -Directory).Count
    $rootFiles = @(Get-ChildItem -LiteralPath $PackageDirectory -File).Count

    Write-Host "culture directories found: $($cultureDirectories.Count)"
    Write-Host "kept:    $($keptNames.Count) ($($keptNames -join ', '))"
    Write-Host "removed: $($removedNames.Count) directories, $removedFiles files, $([math]::Round($removedBytes / 1MB, 2)) MB"
    Write-Host "removed names: $($removedNames -join ', ')"
    if ($skippedNames.Count -eq 0) {
        Write-Host 'skipped (not *.mui only): none'
    }
    else {
        Write-Host "skipped (not *.mui only): $($skippedNames -join ', ')"
    }

    Write-Host "directories: $beforeDirectories -> $afterDirectories"
    Write-Host "files:       $($beforeFiles.Count) -> $($afterFiles.Count)"
    Write-Host "bytes:       $beforeBytes -> $afterBytes"
    Write-Host "root files:  $rootFiles"
}

function Assert-CultureLayout {
    param(
        [Parameter(Mandatory = $true)][string] $PackageDirectory,
        [Parameter(Mandatory = $true)][string] $CulturePattern,
        [Parameter(Mandatory = $true)][string[]] $Keep,
        [Parameter(Mandatory = $true)][int] $MaxRootFiles
    )

    $rootFiles = @(Get-ChildItem -LiteralPath $PackageDirectory -File)
    if ($rootFiles.Count -gt $MaxRootFiles) {
        throw "package root holds $($rootFiles.Count) files, above the $MaxRootFiles baseline; check what dotnet publish or the Windows App SDK added at the root"
    }

    foreach ($name in $Keep) {
        $path = Join-Path $PackageDirectory $name
        if (-not (Test-Path -LiteralPath $path -PathType Container)) {
            throw "package is missing the kept culture directory '$name'; WinUI would fall back to English strings"
        }
    }

    $extra = @(Get-ChildItem -LiteralPath $PackageDirectory -Directory |
        Where-Object { $_.Name -match $CulturePattern -and $Keep -notcontains $_.Name })
    if ($extra.Count -gt 0) {
        $names = @($extra | ForEach-Object { $_.Name }) -join ', '
        throw "package still contains culture directories outside the whitelist: $names; add them to `$KeptCultureNames in eng\package-portable.ps1 or find why they were not pruned"
    }

    Write-Host "root files: $($rootFiles.Count) (baseline max $MaxRootFiles)"
    Write-Host "culture directories: $($Keep -join ', ')"
}

function New-FfmpegVersionFile {
    param(
        [Parameter(Mandatory = $true)][string] $PackageDirectory,
        [Parameter(Mandatory = $true)][string] $MetadataPath,
        [Parameter(Mandatory = $true)][string] $FfmpegVersion,
        [Parameter(Mandatory = $true)][string] $FfmpegSha256,
        [Parameter(Mandatory = $true)][string] $FfprobeSha256
    )

    $ffmpegOutput = Invoke-NativeChecked -FilePath (Join-Path $PackageDirectory 'ffmpeg.exe') -ArgumentList @('-version') -Description 'ffmpeg.exe -version'
    $ffprobeOutput = Invoke-NativeChecked -FilePath (Join-Path $PackageDirectory 'ffprobe.exe') -ArgumentList @('-version') -Description 'ffprobe.exe -version'

    if ($ffmpegOutput -notmatch 'ffmpeg version') {
        throw "ffmpeg.exe -version did not report a version:`n$ffmpegOutput"
    }

    if ($ffprobeOutput -notmatch 'ffprobe version') {
        throw "ffprobe.exe -version did not report a version:`n$ffprobeOutput"
    }

    $metadata = Get-FfmpegMetadata -MetadataPath $MetadataPath
    if ($null -ne $metadata) {
        $versionLine = "Version: $FfmpegVersion"
        $sourceLine = "$($metadata.publisher) $($metadata.build) ($($metadata.license)), source: $($metadata.sourceKind)"
    }
    else {
        $versionLine = 'Version: unknown (not verified: .tools\ffmpeg\source.json is missing)'
        $sourceLine = 'unknown (no pinned metadata; hashes below are computed, not pinned)'
    }

    $lines = @(
        'FFmpeg bundled with ffMeowpeg',
        $versionLine,
        "Source:  $sourceLine",
        "ffmpeg.exe SHA256:  $FfmpegSha256",
        "ffprobe.exe SHA256: $FfprobeSha256",
        'License: GPL v3 (see ffmpeg-LICENSE.txt and ffmpeg-README.txt)',
        '',
        $ffmpegOutput,
        '',
        $ffprobeOutput
    )

    [System.IO.File]::WriteAllLines((Join-Path $PackageDirectory 'ffmpeg-version.txt'), $lines, $Utf8NoBom)
}

function New-FfmpegNoticeFile {
    param(
        [Parameter(Mandatory = $true)][string] $PackageDirectory,
        [Parameter(Mandatory = $true)][string] $FfmpegVersion
    )

    $versionText = if ($FfmpegVersion -eq 'unknown') {
        'version not recorded (no pinned metadata)'
    }
    else {
        "version $FfmpegVersion"
    }

    $lines = @(
        'Third-party notices',
        '',
        'This package bundles FFmpeg and ffprobe binaries from the gyan.dev full build,',
        "$versionText, licensed under the GNU General Public License v3.",
        '',
        'The full license text is in ffmpeg-LICENSE.txt; build configuration and',
        'source revision are in ffmpeg-README.txt and ffmpeg-version.txt.',
        '',
        'FFmpeg source code: https://ffmpeg.org/download.html',
        'Build scripts and binaries: https://www.gyan.dev/ffmpeg/builds/',
        '',
        'ffMeowpeg itself is licensed under the Apache License 2.0 (see LICENSE).'
    )

    [System.IO.File]::WriteAllLines((Join-Path $PackageDirectory 'ffmpeg-NOTICE.txt'), $lines, $Utf8NoBom)
}

function Assert-WindowsBaseline {
    param([string] $Dotnet, [string] $Project, [string] $Installer)

    # Check the evaluated SDK properties, not the Windows SDK version in the TFM.
    $output = & $Dotnet msbuild $Project -nologo -p:Configuration=Release -p:RuntimeIdentifier=win-x64 -p:SelfContained=true '-getProperty:TargetPlatformMinVersion,SupportedOSPlatformVersion'
    if ($LASTEXITCODE -ne 0) { throw 'Could not read Windows platform requirements from MSBuild.' }
    $platform = ($output | Out-String | ConvertFrom-Json).Properties
    $minimum = '10.0.17763.0'
    if ($platform.TargetPlatformMinVersion -ne $minimum -or $platform.SupportedOSPlatformVersion -ne $minimum) {
        throw "Expected Windows $minimum. Got TargetPlatformMinVersion=$($platform.TargetPlatformMinVersion), SupportedOSPlatformVersion=$($platform.SupportedOSPlatformVersion)."
    }

    $minVersion = [regex]::Match([IO.File]::ReadAllText($Installer), '(?im)^\s*MinVersion\s*=\s*([\d.]+)\s*$').Groups[1].Value
    if ($minVersion -ne ([version]$minimum).ToString(3)) {
        throw "Expected the installer to target Windows $minimum. Got MinVersion=$minVersion."
    }
    Write-Host "Minimum Windows version: $minimum (app and installer)"
}

function Resolve-PackageFolder {
    param([string] $Name, [string] $PackageVersion)

    $roots = @($env:NUGET_PACKAGES) + @($env:NUGET_FALLBACK_PACKAGES -split ';')
    foreach ($folder in $roots) {
        if ([string]::IsNullOrWhiteSpace($folder)) { continue }
        $path = Join-Path $folder "$Name\$PackageVersion"
        if (Test-Path -LiteralPath $path -PathType Container) { return $path }
    }
    throw "Cannot locate the restored $Name $PackageVersion to collect its license files."
}

function Copy-RuntimeNotices {
    param([string] $PackageDirectory, [string] $DotnetDirectory)

    # Read the versions actually published. Different SDK patches may carry different runtime packs.
    $config = Get-Content -Raw -LiteralPath (Join-Path $PackageDirectory 'ffMeowpeg.runtimeconfig.json') | ConvertFrom-Json
    $framework = $config.runtimeOptions.includedFrameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' }
    $deps = Get-Content -Raw -LiteralPath (Join-Path $PackageDirectory 'ffMeowpeg.deps.json') | ConvertFrom-Json
    $winApp = $deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'Microsoft.WindowsAppSDK/*' }
    if (-not $framework -or -not $winApp) { throw 'Published runtime metadata is incomplete.' }

    $runtimePath = Resolve-PackageFolder 'microsoft.netcore.app.runtime.win-x64' $framework.version
    $winAppPath = Resolve-PackageFolder 'microsoft.windowsappsdk' ($winApp.Split('/')[1])
    $notices = Join-Path $PackageDirectory 'licenses'
    New-Item -ItemType Directory -Path $notices -Force | Out-Null
    $sources = @{
        'dotnet-Windows-LICENSE.txt' = Join-Path $DotnetDirectory 'LICENSE.txt'
        'dotnet-runtime-LICENSE.txt' = Join-Path $runtimePath 'LICENSE.TXT'
        'dotnet-THIRD-PARTY-NOTICES.txt' = Join-Path $runtimePath 'THIRD-PARTY-NOTICES.TXT'
        'WindowsAppSDK-LICENSE.txt' = Join-Path $winAppPath 'license.txt'
        'WindowsAppSDK-NOTICE.txt' = Join-Path $winAppPath 'NOTICE.txt'
    }
    foreach ($file in $sources.Keys) {
        Copy-Item -LiteralPath $sources[$file] -Destination (Join-Path $notices $file)
        [void] (Assert-PackageFile -PackageDirectory $notices -FileName $file -Description 'runtime notices')
    }
    Write-Host "Runtime notices: Microsoft.NETCore.App $($framework.version), $winApp"
}

function Test-PortableConfigDirectory {
    param([Parameter(Mandatory = $true)][string] $PackageDirectory)

    $configDirectory = Join-Path $PackageDirectory 'config'
    New-Item -ItemType Directory -Path $configDirectory -Force | Out-Null
    $probePath = Join-Path $configDirectory '.write-probe'
    [System.IO.File]::WriteAllText($probePath, 'ok', $Utf8NoBom)
    Remove-Item -LiteralPath $probePath -Force

    if (-not (Get-ChildItem -LiteralPath $configDirectory -Force)) {
        Remove-Item -LiteralPath $configDirectory -Force
    }

    Write-Host 'config: exe-adjacent config\ is writable; settings will use config\settings.json'
}

function Invoke-LaunchProbe {
    param([Parameter(Mandatory = $true)][string] $PackageDirectory)

    $configDirectory = Join-Path $PackageDirectory 'config'
    if (-not [Environment]::UserInteractive) {
        throw 'LaunchProbe requires an interactive Windows desktop. Run the portable build without -LaunchProbe in SSH sessions.'
    }

    $process = Start-Process -FilePath (Join-Path $PackageDirectory 'ffMeowpeg.exe') -WorkingDirectory $PackageDirectory -PassThru
    try {
        $deadline = (Get-Date).AddSeconds(25)
        do {
            Start-Sleep -Milliseconds 500
            $process.Refresh()
            if ($process.HasExited) {
                throw "Launch probe exited before creating the main window (exit code $($process.ExitCode))."
            }
            if ($process.MainWindowHandle -ne [IntPtr]::Zero -and (Test-Path -LiteralPath $configDirectory)) {
                Write-Host 'Launch probe found the application window and portable configuration.'
                return
            }
        } while ((Get-Date) -lt $deadline)
        throw 'Launch probe timed out waiting for the main window and portable configuration.'
    }
    finally {
        if (-not $process.HasExited) {
            [void] $process.CloseMainWindow()
            if (-not $process.WaitForExit(5000)) {
                $process.Kill()
                $process.WaitForExit()
            }
        }
        $process.Dispose()
        if (Test-Path -LiteralPath $configDirectory) {
            Remove-Item -LiteralPath $configDirectory -Recurse -Force
        }
    }
}

$startPath = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($startPath)) {
    $startPath = (Get-Location).ProviderPath
}

$sourceRoot = Split-Path -Parent ([System.IO.Path]::GetFullPath($startPath))
$repoRoot = Get-RepositoryRoot -StartPath $startPath
$dotnetPath = Join-Path $repoRoot '.tools\dotnet\dotnet.exe'
$toolsRoot = Join-Path $repoRoot '.tools'
$appProject = Join-Path $sourceRoot 'src\FfMeowpeg.App\FfMeowpeg.App.csproj'
$fetchScript = Join-Path $sourceRoot 'eng\fetch-ffmpeg.ps1'
$ffmpegDirectory = Join-Path $toolsRoot 'ffmpeg'
$ffmpegMetadataPath = Join-Path $ffmpegDirectory 'source.json'
$artifactsRoot = Join-Path $repoRoot 'artifacts'

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = Get-CsprojVersion -CsprojPath $appProject
}

$fileVersion = Get-FileVersionString -Value $Version
$packageName = "ffMeowpeg-$Version-win-x64-portable"
$packageDirectory = Join-Path $artifactsRoot $packageName
$zipPath = Join-Path $artifactsRoot "$packageName.zip"
$stagingRoot = Join-Path $artifactsRoot '.staging'
$stagingDirectory = Join-Path $stagingRoot $packageName
$temporaryZipPath = Join-Path $stagingRoot "$packageName.zip"
$previousDirectory = Join-Path $stagingRoot "$packageName.previous"
$previousZipPath = Join-Path $stagingRoot "$packageName.zip.previous"

Write-Section "package-portable $Version"
Write-Host "source:       $sourceRoot"
Write-Host "artifacts:    $artifactsRoot"
Write-Host "file version: $fileVersion"

if (-not (Test-Path -LiteralPath $dotnetPath)) {
    throw "project-local .NET SDK not found: $dotnetPath"
}

if (-not $SkipFfmpegFetch) {
    Write-Section 'fetch ffmpeg'
    $fetchArguments = @{}
    if (-not [string]::IsNullOrWhiteSpace($FfmpegSource)) {
        $fetchArguments['Source'] = $FfmpegSource
    }

    & $fetchScript @fetchArguments
    if ($LASTEXITCODE -ne 0) {
        throw "eng\fetch-ffmpeg.ps1 failed with exit code $LASTEXITCODE"
    }
}

$ffmpegExe = Join-Path $ffmpegDirectory 'bin\ffmpeg.exe'
$ffprobeExe = Join-Path $ffmpegDirectory 'bin\ffprobe.exe'
if (-not (Test-Path -LiteralPath $ffmpegExe) -or -not (Test-Path -LiteralPath $ffprobeExe)) {
    throw "FFmpeg binaries missing under $ffmpegDirectory; run eng\fetch-ffmpeg.ps1 first"
}

$ffmpegSha256 = (Get-FileHash -LiteralPath $ffmpegExe -Algorithm SHA256).Hash
$ffprobeSha256 = (Get-FileHash -LiteralPath $ffprobeExe -Algorithm SHA256).Hash

$metadata = Get-FfmpegMetadata -MetadataPath $ffmpegMetadataPath
if ($null -ne $metadata) {
    if ($metadata.ffmpegSha256 -ne $ffmpegSha256 -or $metadata.ffprobeSha256 -ne $ffprobeSha256) {
        throw "installed FFmpeg binaries do not match $ffmpegMetadataPath; rerun eng\fetch-ffmpeg.ps1 -Force"
    }

    $ffmpegVersion = if ([string]::IsNullOrWhiteSpace($metadata.version)) { 'unknown' } else { $metadata.version }
}
else {
    $ffmpegVersion = 'unknown'
    Write-Host 'warning: .tools\ffmpeg\source.json is missing; the FFmpeg version is unknown and its hashes are unpinned'
}

$env:DOTNET_CLI_HOME = Join-Path $toolsRoot 'home'
$env:NUGET_PACKAGES = Join-Path $toolsRoot 'nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_NOLOGO = '1'
$env:MSBUILDDISABLENODEREUSE = '1'
$env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'

New-Item -ItemType Directory -Path $env:DOTNET_CLI_HOME -Force | Out-Null
New-Item -ItemType Directory -Path $env:NUGET_PACKAGES -Force | Out-Null
New-Item -ItemType Directory -Path $stagingRoot -Force | Out-Null

foreach ($leftover in @($stagingDirectory, $previousDirectory)) {
    if (Test-Path -LiteralPath $leftover) {
        Remove-Item -LiteralPath $leftover -Recurse -Force
    }
}

foreach ($leftover in @($temporaryZipPath, $previousZipPath)) {
    if (Test-Path -LiteralPath $leftover) {
        Remove-Item -LiteralPath $leftover -Force
    }
}

Write-Section 'Windows compatibility'
Assert-WindowsBaseline -Dotnet $dotnetPath -Project $appProject -Installer (Join-Path $sourceRoot 'packaging\ffMeowpeg.iss')

Write-Section 'dotnet publish'
$publishArguments = @(
    'publish', $appProject,
    '--configuration', 'Release',
    '--runtime', 'win-x64',
    '--self-contained', 'true',
    '--output', $stagingDirectory,
    '--nologo',
    "-p:Version=$Version",
    "-p:FileVersion=$fileVersion",
    "-p:InformationalVersion=$Version",
    '-p:PublishSingleFile=false',
    '-p:PublishTrimmed=false',
    '-p:DebugType=None',
    '-p:DebugSymbols=false'
)

& $dotnetPath @publishArguments
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Write-Section 'copy assets'
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'ffMeowpeg.exe' -Description 'the application executable')
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'resources.pri' -Description 'compiled XAML resources')
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'Assets\Branding\app.ico' -Description 'the runtime brand icon')
[void] (Assert-PackagePattern -PackageDirectory $stagingDirectory -Pattern 'Microsoft.UI.Xaml*.dll' -Description 'the WinUI 3 runtime')
[void] (Assert-PackagePattern -PackageDirectory $stagingDirectory -Pattern 'Microsoft.WindowsAppRuntime*.dll' -Description 'the Windows App SDK runtime')
foreach ($file in @('coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'System.Private.CoreLib.dll')) {
    [void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName $file -Description 'the self-contained .NET runtime')
}
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'Assets\Branding\app-64.png' -Description 'the title bar icon')
Copy-RuntimeNotices -PackageDirectory $stagingDirectory -DotnetDirectory (Split-Path -Parent $dotnetPath)

Copy-Item -LiteralPath $ffmpegExe -Destination (Join-Path $stagingDirectory 'ffmpeg.exe')
Copy-Item -LiteralPath $ffprobeExe -Destination (Join-Path $stagingDirectory 'ffprobe.exe')

$packagedFfmpegSha256 = (Get-FileHash -LiteralPath (Join-Path $stagingDirectory 'ffmpeg.exe') -Algorithm SHA256).Hash
$packagedFfprobeSha256 = (Get-FileHash -LiteralPath (Join-Path $stagingDirectory 'ffprobe.exe') -Algorithm SHA256).Hash
if ($packagedFfmpegSha256 -ne $ffmpegSha256) {
    throw "packaged ffmpeg.exe hash $packagedFfmpegSha256 does not match the verified source $ffmpegSha256"
}

if ($packagedFfprobeSha256 -ne $ffprobeSha256) {
    throw "packaged ffprobe.exe hash $packagedFfprobeSha256 does not match the verified source $ffprobeSha256"
}

$ffmpegLicense = Join-Path $ffmpegDirectory 'LICENSE'
$ffmpegReadme = Join-Path $ffmpegDirectory 'README.txt'
if (Test-Path -LiteralPath $ffmpegLicense) {
    Copy-Item -LiteralPath $ffmpegLicense -Destination (Join-Path $stagingDirectory 'ffmpeg-LICENSE.txt')
}
else {
    throw "FFmpeg license file is missing: $ffmpegLicense"
}

if (Test-Path -LiteralPath $ffmpegReadme) {
    Copy-Item -LiteralPath $ffmpegReadme -Destination (Join-Path $stagingDirectory 'ffmpeg-README.txt')
}

$projectLicense = Join-Path $sourceRoot 'LICENSE'
if (Test-Path -LiteralPath $projectLicense) {
    Copy-Item -LiteralPath $projectLicense -Destination (Join-Path $stagingDirectory 'LICENSE')
}

$projectNotice = Join-Path $sourceRoot 'NOTICE'
if (Test-Path -LiteralPath $projectNotice) {
    Copy-Item -LiteralPath $projectNotice -Destination (Join-Path $stagingDirectory 'NOTICE')
}

New-FfmpegVersionFile -PackageDirectory $stagingDirectory -MetadataPath $ffmpegMetadataPath -FfmpegVersion $ffmpegVersion -FfmpegSha256 $ffmpegSha256 -FfprobeSha256 $ffprobeSha256
New-FfmpegNoticeFile -PackageDirectory $stagingDirectory -FfmpegVersion $ffmpegVersion

Write-Section 'prune MUI cultures'
Remove-UnusedCultureDirectories -PackageDirectory $stagingDirectory -CulturePattern $CultureDirectoryPattern -Keep $KeptCultureNames

Write-Section 'verify'
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'ffmpeg.exe' -Description 'the bundled ffmpeg executable')
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'ffprobe.exe' -Description 'the bundled ffprobe executable')
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'ffmpeg-LICENSE.txt' -Description 'the FFmpeg license')
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'ffmpeg-version.txt' -Description 'the FFmpeg version file')
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'LICENSE' -Description 'the ffMeowpeg license')
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'NOTICE' -Description 'the license carve-out notice')
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'Assets\Branding\app.ico' -Description 'the runtime brand icon')
[void] (Assert-PackageFile -PackageDirectory $stagingDirectory -FileName 'Assets\Branding\LICENSE.txt' -Description 'the brand artwork license')

Assert-CultureLayout -PackageDirectory $stagingDirectory -CulturePattern $CultureDirectoryPattern -Keep $KeptCultureNames -MaxRootFiles $MaxRootFileCount

$ffmpegCheck = Invoke-NativeChecked -FilePath (Join-Path $stagingDirectory 'ffmpeg.exe') -ArgumentList @('-version') -Description 'bundled ffmpeg.exe -version'
$ffprobeCheck = Invoke-NativeChecked -FilePath (Join-Path $stagingDirectory 'ffprobe.exe') -ArgumentList @('-version') -Description 'bundled ffprobe.exe -version'
Write-Host (($ffmpegCheck -split "`n")[0])
Write-Host (($ffprobeCheck -split "`n")[0])
Write-Host "ffmpeg.exe sha256:  $packagedFfmpegSha256"
Write-Host "ffprobe.exe sha256: $packagedFfprobeSha256"

Test-PortableConfigDirectory -PackageDirectory $stagingDirectory

if ($LaunchProbe) {
    Write-Section 'launch probe'
    Invoke-LaunchProbe -PackageDirectory $stagingDirectory
}

Assert-NoDebugSymbols -PackageDirectory $stagingDirectory

$files = @(Get-ChildItem -LiteralPath $stagingDirectory -Recurse -File)
$packageBytes = ($files | Measure-Object -Property Length -Sum).Sum

$zipBytes = $null
$zipSha256 = $null
if (-not $NoZip) {
    Write-Section 'zip'
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stagingDirectory,
        $temporaryZipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)
    $zipBytes = (Get-Item -LiteralPath $temporaryZipPath).Length
    $zipSha256 = (Get-FileHash -LiteralPath $temporaryZipPath -Algorithm SHA256).Hash
}

Write-Section 'publish artifacts'
if (Test-Path -LiteralPath $packageDirectory) {
    Move-Item -LiteralPath $packageDirectory -Destination $previousDirectory
}

try {
    Move-Item -LiteralPath $stagingDirectory -Destination $packageDirectory
}
catch {
    if (Test-Path -LiteralPath $previousDirectory) {
        Move-Item -LiteralPath $previousDirectory -Destination $packageDirectory
    }

    throw
}

if (Test-Path -LiteralPath $previousDirectory) {
    Remove-Item -LiteralPath $previousDirectory -Recurse -Force
}

if ($null -ne $zipBytes) {
    if (Test-Path -LiteralPath $zipPath) {
        Move-Item -LiteralPath $zipPath -Destination $previousZipPath
    }

    try {
        Move-Item -LiteralPath $temporaryZipPath -Destination $zipPath
    }
    catch {
        if (Test-Path -LiteralPath $previousZipPath) {
            Move-Item -LiteralPath $previousZipPath -Destination $zipPath
        }

        throw
    }

    if (Test-Path -LiteralPath $previousZipPath) {
        Remove-Item -LiteralPath $previousZipPath -Force
    }
}

Write-Section 'summary'
Write-Host "package:   $packageDirectory"
Write-Host "files:     $($files.Count)"
Write-Host "size:      $([math]::Round($packageBytes / 1MB, 1)) MB"
Write-Host "ffmpeg:    $ffmpegVersion ($packagedFfmpegSha256)"
Write-Host "ffprobe:   $packagedFfprobeSha256"
if ($null -ne $zipBytes) {
    Write-Host "zip:       $zipPath"
    Write-Host "zip size:  $([math]::Round($zipBytes / 1MB, 1)) MB"
    Write-Host "zip sha256: $zipSha256"
}

Write-Host 'done'
