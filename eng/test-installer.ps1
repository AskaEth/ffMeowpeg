<#
.SYNOPSIS
Silently installs, verifies and uninstalls the ffMeowpeg installer.

.DESCRIPTION
Exercises artifacts\ffMeowpeg-<version>-win-x64-setup.exe the way an unattended
deployment would: /VERYSILENT /SUPPRESSMSGBOXES /NORESTART into a temporary
directory, then checks the application files, Start Menu/desktop shortcuts and the
uninstall registry entry.

The default test directory is C:\Program Files\ffMeowpeg-installer-test so the
installed folder inherits the same ACL as the real default location
({autopf}\ffMeowpeg). That ACL is checked to show standard users cannot write to
the install directory; the application then falls back to
%LOCALAPPDATA%\ffMeowpeg\config\settings.json (see ConfigPaths in
src\FfMeowpeg.App\Services\SettingsService.cs).

Uninstall is tested twice: once with the silent default (keep configuration) and,
when %LOCALAPPDATA%\ffMeowpeg did not exist before the test, once with
/DELETECONFIG (remove configuration). The script refuses to run when a real
ffMeowpeg installation, Start Menu group or uninstall entry already exists, so it
cannot clobber a user's installation.

Requires an elevated PowerShell session (the installer needs admin). Installer and
uninstaller logs are written to artifacts\installer-test\.

.PARAMETER SetupPath
Setup executable to test. Defaults to the newest artifacts\ffMeowpeg-*-setup.exe.

.PARAMETER InstallDir
Temporary install directory. Must not exist before the test.

.PARAMETER WorkDir
Directory for installer/uninstaller logs. Defaults to artifacts\installer-test.

.PARAMETER SkipDeleteConfigTest
Only test the default silent uninstall (keep configuration).

.PARAMETER KeepTestFiles
Leave the test install directory and test configuration behind for inspection.

.EXAMPLE
.\eng\test-installer.ps1

.EXAMPLE
.\eng\test-installer.ps1 -SetupPath .\artifacts\ffMeowpeg-0.1.0-win-x64-setup.exe
#>
[CmdletBinding()]
param(
    [string] $SetupPath,

    [string] $InstallDir,

    [string] $WorkDir,

    [switch] $SkipDeleteConfigTest,

    [switch] $KeepTestFiles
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

function Start-NativeProcess {
    param(
        [Parameter(Mandatory = $true)][string] $FilePath,
        [Parameter(Mandatory = $true)][string[]] $ArgumentList,
        [Parameter(Mandatory = $true)][string] $Description
    )

    $process = Start-Process -FilePath $FilePath -ArgumentList $ArgumentList -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        throw "$Description failed with exit code $($process.ExitCode)"
    }
}

function Wait-ForCondition {
    param(
        [Parameter(Mandatory = $true)][scriptblock] $Condition,
        [int] $TimeoutSeconds = 180
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if (& $Condition) {
            return $true
        }

        Start-Sleep -Milliseconds 500
    }

    return $false
}

function Add-Result {
    param(
        [Parameter(Mandatory = $true)][string] $Name,
        [Parameter(Mandatory = $true)][bool] $Passed,
        [string] $Detail = ''
    )

    $script:results.Add([pscustomobject]@{
        Name = $Name
        Passed = $Passed
        Detail = $Detail
    })

    $status = if ($Passed) { 'PASS' } else { 'FAIL' }
    if ([string]::IsNullOrWhiteSpace($Detail)) {
        Write-Host "[$status] $Name"
    }
    else {
        Write-Host "[$status] $Name ($Detail)"
    }
}

function Test-ShortcutTarget {
    param(
        [Parameter(Mandatory = $true)][string] $ShortcutPath,
        [Parameter(Mandatory = $true)][string] $ExpectedTarget
    )

    if (-not (Test-Path -LiteralPath $ShortcutPath)) {
        return $false
    }

    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($ShortcutPath)
    return [string]::Equals($shortcut.TargetPath, $ExpectedTarget, [System.StringComparison]::OrdinalIgnoreCase)
}

$startPath = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($startPath)) {
    $startPath = (Get-Location).ProviderPath
}

$repoRoot = Get-RepositoryRoot -StartPath $startPath
$sourceRoot = Split-Path -Parent ([System.IO.Path]::GetFullPath($startPath))
$artifactsRoot = Join-Path $repoRoot 'artifacts'
$issPath = Join-Path $sourceRoot 'packaging\ffMeowpeg.iss'
$configDir = Join-Path $env:LOCALAPPDATA 'ffMeowpeg'
$startMenuDir = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\ffMeowpeg'
$desktopShortcut = Join-Path $env:PUBLIC 'Desktop\ffMeowpeg.lnk'

if ([string]::IsNullOrWhiteSpace($SetupPath)) {
    $candidate = Get-ChildItem -LiteralPath $artifactsRoot -Filter 'ffMeowpeg-*-win-x64-setup.exe' -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if ($null -eq $candidate) {
        throw "no installer found under $artifactsRoot; run eng\package-installer.ps1 first"
    }

    $SetupPath = $candidate.FullName
}

$SetupPath = (Resolve-Path -LiteralPath $SetupPath).Path
$setupFile = Get-Item -LiteralPath $SetupPath
$setupVersion = $setupFile.VersionInfo.ProductVersion.Trim()

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Join-Path $env:ProgramFiles 'ffMeowpeg-installer-test'
}

if ([string]::IsNullOrWhiteSpace($WorkDir)) {
    $WorkDir = Join-Path $artifactsRoot 'installer-test'
}

$isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    throw 'the installer test must run from an elevated PowerShell session'
}

if (-not (Test-Path -LiteralPath $issPath)) {
    throw "installer script not found: $issPath"
}

$appIdMatch = [regex]::Match([System.IO.File]::ReadAllText($issPath), 'AppId=\{\{([^}\r\n]+)\}')
if (-not $appIdMatch.Success) {
    throw "could not read AppId from $issPath"
}

$uninstallKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{$($appIdMatch.Groups[1].Value)}_is1"
$configExistedBefore = Test-Path -LiteralPath $configDir

Write-Section 'preflight'
Write-Host "setup:       $SetupPath"
Write-Host "version:     $setupVersion"
Write-Host "install dir: $InstallDir"
Write-Host "work dir:    $WorkDir"
Write-Host "config dir:  $configDir (existed before: $configExistedBefore)"

if (Test-Path -LiteralPath $InstallDir) {
    throw "test install directory already exists: $InstallDir; remove it or pass -InstallDir"
}

if (Test-Path -LiteralPath $startMenuDir) {
    throw "a ffMeowpeg Start Menu group already exists: $startMenuDir; refusing to overwrite it"
}

if (Test-Path -LiteralPath $desktopShortcut) {
    throw "a ffMeowpeg desktop shortcut already exists: $desktopShortcut; refusing to overwrite it"
}

if (Test-Path -LiteralPath $uninstallKey) {
    throw "a ffMeowpeg uninstall entry already exists: $uninstallKey; refusing to overwrite it"
}

New-Item -ItemType Directory -Path $WorkDir -Force | Out-Null

$script:results = New-Object System.Collections.Generic.List[object]
$installLog = Join-Path $WorkDir 'install.log'
$uninstallKeepLog = Join-Path $WorkDir 'uninstall-keep.log'
$uninstallDeleteLog = Join-Path $WorkDir 'uninstall-delete.log'
foreach ($log in @($installLog, $uninstallKeepLog, $uninstallDeleteLog)) {
    if (Test-Path -LiteralPath $log) {
        Remove-Item -LiteralPath $log -Force
    }
}

function Install-TestPackage {
    param([switch] $DesktopShortcut)

    $arguments = @(
        '/VERYSILENT',
        '/SUPPRESSMSGBOXES',
        '/NORESTART',
        "/DIR=`"$InstallDir`"",
        "/LOG=`"$installLog`""
    )

    if ($DesktopShortcut) {
        $arguments += '/TASKS=desktopicon'
    }

    Start-NativeProcess -FilePath $SetupPath -ArgumentList $arguments -Description 'silent install'
    $installed = Wait-ForCondition -Condition { Test-Path -LiteralPath (Join-Path $InstallDir 'ffMeowpeg.exe') }
    if (-not $installed) {
        throw "silent install did not create $(Join-Path $InstallDir 'ffMeowpeg.exe'); see $installLog"
    }
}

function Uninstall-TestPackage {
    param(
        [Parameter(Mandatory = $true)][string] $LogPath,
        [switch] $DeleteConfig
    )

    $uninstaller = Join-Path $InstallDir 'unins000.exe'
    if (-not (Test-Path -LiteralPath $uninstaller)) {
        throw "uninstaller not found: $uninstaller"
    }

    $arguments = @(
        '/VERYSILENT',
        '/SUPPRESSMSGBOXES',
        '/NORESTART',
        "/LOG=`"$LogPath`""
    )

    if ($DeleteConfig) {
        $arguments += '/DELETECONFIG'
    }

    Start-NativeProcess -FilePath $uninstaller -ArgumentList $arguments -Description 'silent uninstall'
    $removed = Wait-ForCondition -Condition { -not (Test-Path -LiteralPath (Join-Path $InstallDir 'ffMeowpeg.exe')) }
    if (-not $removed) {
        $tail = @()
        if (Test-Path -LiteralPath $LogPath) {
            $tail = @(Get-Content -LiteralPath $LogPath -Tail 10)
        }

        throw "silent uninstall did not remove ffMeowpeg.exe; log tail:`n$($tail -join "`n")"
    }
}

$fatalError = $null
try {
    Write-Section 'install'
    Install-TestPackage -DesktopShortcut
    [void] (Wait-ForCondition -Condition { Test-Path -LiteralPath $startMenuDir } -TimeoutSeconds 30)
    [void] (Wait-ForCondition -Condition { Test-Path -LiteralPath $uninstallKey } -TimeoutSeconds 30)

    Write-Section 'verify installed files'
    $appExe = Join-Path $InstallDir 'ffMeowpeg.exe'
    foreach ($name in @('ffMeowpeg.exe', 'ffmpeg.exe', 'ffprobe.exe', 'resources.pri', 'ffmpeg-LICENSE.txt', 'ffmpeg-version.txt', 'LICENSE')) {
        Add-Result -Name "installed file: $name" -Passed (Test-Path -LiteralPath (Join-Path $InstallDir $name))
    }

    Add-Result -Name 'no PDB files installed' -Passed (@(Get-ChildItem -LiteralPath $InstallDir -Recurse -File -Filter '*.pdb').Count -eq 0)

    Write-Section 'verify shortcuts'
    $startMenuShortcut = Join-Path $startMenuDir 'ffMeowpeg.lnk'
    Add-Result -Name 'Start Menu shortcut exists' -Passed (Test-Path -LiteralPath $startMenuShortcut) -Detail $startMenuShortcut
    Add-Result -Name 'Start Menu shortcut targets ffMeowpeg.exe' -Passed (Test-ShortcutTarget -ShortcutPath $startMenuShortcut -ExpectedTarget $appExe)
    Add-Result -Name 'desktop shortcut exists (optional task selected)' -Passed (Test-Path -LiteralPath $desktopShortcut) -Detail $desktopShortcut
    Add-Result -Name 'desktop shortcut targets ffMeowpeg.exe' -Passed (Test-ShortcutTarget -ShortcutPath $desktopShortcut -ExpectedTarget $appExe)

    $uninstallShortcuts = @(Get-ChildItem -LiteralPath $startMenuDir -Filter '*.lnk' -File | Where-Object { $_.FullName -ne $startMenuShortcut })
    $uninstallShortcutTarget = Join-Path $InstallDir 'unins000.exe'
    $uninstallShortcutFound = @($uninstallShortcuts | Where-Object {
            Test-ShortcutTarget -ShortcutPath $_.FullName -ExpectedTarget $uninstallShortcutTarget
        }).Count -gt 0
    Add-Result -Name 'Start Menu uninstall shortcut targets unins000.exe' -Passed $uninstallShortcutFound

    Write-Section 'verify registry'
    $uninstallEntry = Get-ItemProperty -LiteralPath $uninstallKey -ErrorAction SilentlyContinue
    Add-Result -Name 'uninstall registry entry exists' -Passed ($null -ne $uninstallEntry) -Detail $uninstallKey
    if ($null -ne $uninstallEntry) {
        Add-Result -Name 'uninstall DisplayName' -Passed ($uninstallEntry.DisplayName -like 'ffMeowpeg*') -Detail $uninstallEntry.DisplayName
        Add-Result -Name 'uninstall DisplayVersion' -Passed ($uninstallEntry.DisplayVersion -eq $setupVersion) -Detail $uninstallEntry.DisplayVersion
        Add-Result -Name 'uninstall DisplayIcon points into install dir' -Passed ($uninstallEntry.DisplayIcon -like "$InstallDir*") -Detail $uninstallEntry.DisplayIcon
    }

    Write-Section 'verify install directory ACL (config fallback precondition)'
    $acl = Get-Acl -LiteralPath $InstallDir
    $usersSid = 'S-1-5-32-545'
    $usersEntries = @($acl.Access | Where-Object {
            try {
                $sid = $_.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value
                $sid -eq $usersSid
            }
            catch {
                $false
            }
        })
    $writeMask = [System.Security.AccessControl.FileSystemRights]::Write
    $usersWithWrite = @($usersEntries | Where-Object { ($_.FileSystemRights -band $writeMask) -ne 0 })
    Add-Result -Name 'standard users have no write access to the install directory' -Passed ($usersEntries.Count -gt 0 -and $usersWithWrite.Count -eq 0) -Detail "$($usersEntries.Count) Users ACE(s), $($usersWithWrite.Count) writable"
    Write-Host 'ACL:'
    & icacls.exe $InstallDir | ForEach-Object { Write-Host "  $_" }

    Write-Section 'verify configuration fallback evidence'
    $settingsService = Join-Path $sourceRoot 'src\FfMeowpeg.App\Services\SettingsService.cs'
    $source = [System.IO.File]::ReadAllText($settingsService)
    $probeFirst = $source -match 'ResolveConfigDirectory' -and $source -match 'IsWritable\(portableDirectory\)' -and $source -match 'LocalApplicationData'
    Add-Result -Name 'ConfigPaths probes the exe folder and falls back to %LOCALAPPDATA%' -Passed $probeFirst -Detail $settingsService
    Write-Host "fallback config path: $(Join-Path $configDir 'config\settings.json')"

    if ($configExistedBefore) {
        Write-Host 'warning: %LOCALAPPDATA%\ffMeowpeg already existed; skipping config keep/delete tests'
    }
    else {
        Write-Section 'uninstall (default: keep configuration)'
        $configSettings = Join-Path $configDir 'config\settings.json'
        New-Item -ItemType Directory -Path (Split-Path -Parent $configSettings) -Force | Out-Null
        [System.IO.File]::WriteAllText($configSettings, '{"probe":"ffMeowpeg-installer-test"}')

        Uninstall-TestPackage -LogPath $uninstallKeepLog

        $dirRemoved = Wait-ForCondition -Condition { -not (Test-Path -LiteralPath $InstallDir) } -TimeoutSeconds 60
        Add-Result -Name 'uninstall removed the install directory' -Passed $dirRemoved -Detail $InstallDir
        Add-Result -Name 'uninstall removed the Start Menu group' -Passed (-not (Test-Path -LiteralPath $startMenuDir))
        Add-Result -Name 'uninstall removed the desktop shortcut' -Passed (-not (Test-Path -LiteralPath $desktopShortcut))
        Add-Result -Name 'uninstall removed the registry entry' -Passed (-not (Test-Path -LiteralPath $uninstallKey))
        Add-Result -Name 'default silent uninstall kept configuration' -Passed (Test-Path -LiteralPath $configSettings) -Detail $configSettings

        if (-not $SkipDeleteConfigTest) {
            Write-Section 'uninstall (explicit /DELETECONFIG)'
            Install-TestPackage
            New-Item -ItemType Directory -Path (Split-Path -Parent $configSettings) -Force | Out-Null
            [System.IO.File]::WriteAllText($configSettings, '{"probe":"ffMeowpeg-installer-test"}')
            Uninstall-TestPackage -LogPath $uninstallDeleteLog -DeleteConfig

            $configRemoved = Wait-ForCondition -Condition { -not (Test-Path -LiteralPath $configDir) } -TimeoutSeconds 30
            Add-Result -Name '/DELETECONFIG removed the configuration directory' -Passed $configRemoved -Detail $configDir
        }
    }
}
catch {
    $fatalError = $_
    Add-Result -Name 'test run completed without a fatal error' -Passed $false -Detail $_.Exception.Message
    Write-Host "fatal: $($_.Exception.Message)"
}
finally {
    if (-not $KeepTestFiles) {
        if (Test-Path -LiteralPath $InstallDir) {
            $uninstaller = Join-Path $InstallDir 'unins000.exe'
            if (Test-Path -LiteralPath $uninstaller) {
                try {
                    Start-NativeProcess -FilePath $uninstaller -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -Description 'cleanup uninstall'
                    [void] (Wait-ForCondition -Condition { -not (Test-Path -LiteralPath (Join-Path $InstallDir 'ffMeowpeg.exe')) } -TimeoutSeconds 60)
                }
                catch {
                    Write-Host "cleanup uninstall failed: $($_.Exception.Message)"
                }
            }

            if (Test-Path -LiteralPath $InstallDir) {
                Remove-Item -LiteralPath $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }

        if (Test-Path -LiteralPath $startMenuDir) {
            Remove-Item -LiteralPath $startMenuDir -Recurse -Force -ErrorAction SilentlyContinue
        }

        if (Test-Path -LiteralPath $desktopShortcut) {
            Remove-Item -LiteralPath $desktopShortcut -Force -ErrorAction SilentlyContinue
        }

        if (-not $configExistedBefore -and (Test-Path -LiteralPath $configDir)) {
            Remove-Item -LiteralPath $configDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Section 'summary'
$passed = @($script:results | Where-Object { $_.Passed }).Count
$failed = @($script:results | Where-Object { -not $_.Passed }).Count
Write-Host "checks:  $($script:results.Count)"
Write-Host "passed:  $passed"
Write-Host "failed:  $failed"
Write-Host "logs:    $WorkDir"
Write-Host "install log:     $installLog"
Write-Host "uninstall logs:  $uninstallKeepLog, $uninstallDeleteLog"

if ($null -ne $fatalError) {
    throw "installer test failed: $($fatalError.Exception.Message)"
}

if ($failed -gt 0) {
    throw "$failed installer check(s) failed"
}

Write-Host 'done'
