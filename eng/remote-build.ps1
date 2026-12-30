<#
.SYNOPSIS
Builds a branch in an isolated worktree using the project-local .NET toolchain.

.DESCRIPTION
Native tools (git, dotnet) are launched through redirected process handles, so
their stderr is captured as log text instead of being turned into a PowerShell
terminating error. Build and test run to completion, keep their real exit codes,
and every log path printed in the summary exists on disk.

.EXAMPLE
.\eng\remote-build.ps1 -Branch feat/m1-solution-scaffold-and-build-chain -Name m1

.EXAMPLE
.\eng\remote-build.ps1 -Branch main -SkipTests
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Branch,

    [string] $Name,

    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release',

    [switch] $SkipTests,

    [int] $LockTimeoutSeconds = 900
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function ConvertTo-ArgumentString {
    param([string[]] $ArgumentList = @())

    $parts = foreach ($argument in $ArgumentList) {
        if ([string]::IsNullOrEmpty($argument)) {
            '""'
        }
        elseif ($argument -match '[\s"]') {
            '"' + ($argument -replace '"', '\"') + '"'
        }
        else {
            $argument
        }
    }

    return ($parts -join ' ')
}

function Invoke-CapturedProcess {
    param(
        [Parameter(Mandatory = $true)][string] $FilePath,
        [string[]] $ArgumentList = @(),
        [string] $WorkingDirectory,
        [string] $LogPath
    )

    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $FilePath
    $startInfo.Arguments = ConvertTo-ArgumentString -ArgumentList $ArgumentList
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $startInfo.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)

    if (-not [string]::IsNullOrWhiteSpace($WorkingDirectory)) {
        $startInfo.WorkingDirectory = $WorkingDirectory
    }

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo

    try {
        if (-not $process.Start()) {
            throw "Failed to start process: $FilePath"
        }

        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()

        $standardOutput = $stdoutTask.Result
        $standardError = $stderrTask.Result
        $exitCode = $process.ExitCode
    }
    finally {
        $process.Dispose()
    }

    $combined = New-Object System.Text.StringBuilder
    [void] $combined.Append($standardOutput)
    if (-not [string]::IsNullOrWhiteSpace($standardError)) {
        if ($standardOutput.Length -gt 0 -and -not $standardOutput.EndsWith("`n")) {
            [void] $combined.Append("`n")
        }

        [void] $combined.Append("--- stderr ---`n")
        [void] $combined.Append($standardError)
        if (-not $standardError.EndsWith("`n")) {
            [void] $combined.Append("`n")
        }
    }

    $text = $combined.ToString()
    if (-not [string]::IsNullOrWhiteSpace($LogPath)) {
        [System.IO.File]::WriteAllText($LogPath, $text, $utf8NoBom)
    }

    return New-Object PSObject -Property @{
        ExitCode = $exitCode
        StandardOutput = $standardOutput
        StandardError = $standardError
        Text = $text
    }
}

function Invoke-Git {
    param(
        [Parameter(Mandatory = $true)][string[]] $ArgumentList,
        [string] $WorkingDirectory
    )

    return Invoke-CapturedProcess -FilePath 'git' -ArgumentList $ArgumentList -WorkingDirectory $WorkingDirectory
}

function Get-RepositoryRoot {
    param([Parameter(Mandatory = $true)][string] $StartPath)

    $probe = Invoke-Git -ArgumentList @('-C', $StartPath, 'rev-parse', '--git-common-dir')
    if ($probe.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($probe.StandardOutput)) {
        $probe = Invoke-Git -ArgumentList @('-C', $StartPath, 'rev-parse', '--show-toplevel')
        if ($probe.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($probe.StandardOutput)) {
            $detail = $probe.StandardError.Trim()
            throw "Not inside a git repository: $StartPath $detail"
        }

        return [System.IO.Path]::GetFullPath($probe.StandardOutput.Trim())
    }

    $commonDir = $probe.StandardOutput.Trim()
    if (-not [System.IO.Path]::IsPathRooted($commonDir)) {
        $commonDir = Join-Path $StartPath $commonDir
    }

    return (Split-Path -Parent ([System.IO.Path]::GetFullPath($commonDir)))
}

function Enter-BuildLock {
    param(
        [Parameter(Mandatory = $true)][string] $LockPath,
        [Parameter(Mandatory = $true)][int] $TimeoutSeconds
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ($true) {
        try {
            return [System.IO.File]::Open(
                $LockPath,
                [System.IO.FileMode]::OpenOrCreate,
                [System.IO.FileAccess]::ReadWrite,
                [System.IO.FileShare]::None)
        }
        catch [System.IO.IOException] {
            if ((Get-Date) -ge $deadline) {
                throw "Timed out after $TimeoutSeconds seconds waiting for build lock: $LockPath"
            }

            Start-Sleep -Seconds 2
        }
    }
}

function Get-Slug {
    param([Parameter(Mandatory = $true)][string] $Value)

    $slug = ($Value -replace '[^A-Za-z0-9._-]', '-').Trim('-', '.')
    if ([string]::IsNullOrWhiteSpace($slug)) {
        return 'build'
    }

    return $slug
}

function Get-FailedTestNames {
    param(
        [string] $TrxPath,
        [string] $ConsoleLogPath
    )

    $names = New-Object System.Collections.Generic.List[string]

    if (-not [string]::IsNullOrWhiteSpace($TrxPath) -and (Test-Path -LiteralPath $TrxPath)) {
        try {
            $trx = New-Object System.Xml.XmlDocument
            $trx.Load($TrxPath)
            $namespace = New-Object System.Xml.XmlNamespaceManager($trx.NameTable)
            $namespace.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
            foreach ($result in $trx.SelectNodes('//t:UnitTestResult[@outcome="Failed"]', $namespace)) {
                $names.Add($result.GetAttribute('testName'))
            }
        }
        catch {
            Write-Host "warning: could not parse $TrxPath : $($_.Exception.Message)"
        }
    }

    if ($names.Count -eq 0 -and -not [string]::IsNullOrWhiteSpace($ConsoleLogPath) -and (Test-Path -LiteralPath $ConsoleLogPath)) {
        foreach ($line in [System.IO.File]::ReadLines($ConsoleLogPath, [System.Text.Encoding]::UTF8)) {
            if ($line -match '(?<name>\S+)\s+\[FAIL\]\s*$') {
                $names.Add($Matches['name'].Trim())
            }
        }
    }

    return @($names | Select-Object -Unique)
}

function Get-LogTail {
    param(
        [Parameter(Mandatory = $true)][string] $LogPath,
        [int] $LineCount = 40
    )

    if (-not (Test-Path -LiteralPath $LogPath)) {
        return @()
    }

    $lines = [System.IO.File]::ReadAllLines($LogPath, [System.Text.Encoding]::UTF8)
    if ($lines.Count -le $LineCount) {
        return $lines
    }

    return $lines[($lines.Count - $LineCount)..($lines.Count - 1)]
}

function Write-Section {
    param([Parameter(Mandatory = $true)][string] $Text)

    Write-Host ''
    Write-Host "=== $Text ==="
}

$startPath = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($startPath)) {
    $startPath = (Get-Location).ProviderPath
}

$root = Get-RepositoryRoot -StartPath $startPath
$buildsDir = Join-Path $root '.builds'
$logsDir = Join-Path $buildsDir 'logs'
$lockPath = Join-Path $buildsDir 'remote-build.lock'
$dotnetPath = Join-Path $root '.tools\dotnet\dotnet.exe'
$slug = Get-Slug -Value ($(if ($Name) { $Name } else { $Branch }))
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$worktreePath = Join-Path $buildsDir $slug
$solutionName = 'ffMeowpeg.sln'
$testProjectName = 'tests\FfMeowpeg.Core.Tests\FfMeowpeg.Core.Tests.csproj'

New-Item -ItemType Directory -Path $buildsDir -Force | Out-Null
New-Item -ItemType Directory -Path $logsDir -Force | Out-Null

$lockHandle = $null
$locked = $false
$exitCode = 0
$buildExitCode = $null
$testExitCode = $null
$testStarted = $false
$summaryLines = New-Object System.Collections.Generic.List[string]
$buildLog = Join-Path $logsDir "$slug-$stamp-build.log"
$testLog = Join-Path $logsDir "$slug-$stamp-test.log"
$trxName = "$slug-$stamp-results.trx"
$trxPath = Join-Path $logsDir $trxName
$summaryLog = Join-Path $logsDir "$slug-$stamp-summary.txt"
$commit = '(unknown)'
$overallStarted = Get-Date

function Add-Summary {
    param([string] $Line)

    $summaryLines.Add($Line)
    Write-Host $Line
}

try {
    if (-not (Test-Path -LiteralPath $dotnetPath)) {
        throw "Project-local .NET SDK not found: $dotnetPath (repository root resolved to $root)"
    }

    $rootSolutionPath = Join-Path $root $solutionName
    if (-not (Test-Path -LiteralPath $rootSolutionPath)) {
        throw "Repository root resolved to $root but $solutionName is missing there"
    }

    $lockHandle = Enter-BuildLock -LockPath $lockPath -TimeoutSeconds $LockTimeoutSeconds
    $locked = $true

    Write-Section "remote-build $slug"
    Add-Summary "branch:        $Branch"
    Add-Summary "configuration: $Configuration"
    Add-Summary "skip tests:    $([bool]$SkipTests)"
    Add-Summary "root:          $root"
    Add-Summary "worktree:      $worktreePath"

    $fetch = Invoke-Git -ArgumentList @('-C', $root, 'fetch', '--quiet', 'origin', $Branch)
    if ($fetch.ExitCode -ne 0) {
        $fetchError = $fetch.StandardError.Trim()
        throw "git fetch origin $Branch failed with exit code $($fetch.ExitCode): $fetchError"
    }

    $commitResult = Invoke-Git -ArgumentList @('-C', $root, 'rev-parse', 'FETCH_HEAD')
    if ($commitResult.ExitCode -ne 0) {
        throw "git rev-parse FETCH_HEAD failed with exit code $($commitResult.ExitCode)"
    }

    $commit = $commitResult.StandardOutput.Trim()
    Add-Summary "commit:        $commit"

    if (Test-Path -LiteralPath $worktreePath) {
        [void] (Invoke-Git -ArgumentList @('-C', $root, 'worktree', 'remove', '--force', $worktreePath))
        if (Test-Path -LiteralPath $worktreePath) {
            Remove-Item -LiteralPath $worktreePath -Recurse -Force
        }

        [void] (Invoke-Git -ArgumentList @('-C', $root, 'worktree', 'prune'))
    }

    $add = Invoke-Git -ArgumentList @('-C', $root, 'worktree', 'add', '--detach', $worktreePath, $commit)
    if ($add.ExitCode -ne 0) {
        throw "git worktree add failed with exit code $($add.ExitCode): $($add.StandardError.Trim())"
    }

    $env:DOTNET_CLI_HOME = Join-Path $root '.tools\home'
    $env:NUGET_PACKAGES = Join-Path $root '.tools\nuget'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'

    New-Item -ItemType Directory -Path $env:DOTNET_CLI_HOME -Force | Out-Null
    New-Item -ItemType Directory -Path $env:NUGET_PACKAGES -Force | Out-Null

    $solutionPath = Join-Path $worktreePath $solutionName
    $testProjectPath = Join-Path $worktreePath $testProjectName

    Write-Section 'dotnet build'
    $buildStarted = Get-Date
    $build = Invoke-CapturedProcess -FilePath $dotnetPath -WorkingDirectory $worktreePath -LogPath $buildLog -ArgumentList @(
        'build', $solutionPath, '--configuration', $Configuration, '--nologo')
    $buildSeconds = [int] ((Get-Date) - $buildStarted).TotalSeconds
    if (-not [string]::IsNullOrWhiteSpace($build.Text)) {
        Write-Host $build.Text.TrimEnd()
    }

    $buildExitCode = $build.ExitCode
    Add-Summary "build exit:    $buildExitCode after $buildSeconds s"

    if ($buildExitCode -ne 0) {
        $exitCode = $buildExitCode
    }
    elseif ($SkipTests) {
        Add-Summary 'test exit:     skipped'
    }
    else {
        Write-Section 'dotnet test'
        $testStarted = $true
        $testStartedAt = Get-Date
        $test = Invoke-CapturedProcess -FilePath $dotnetPath -WorkingDirectory $worktreePath -LogPath $testLog -ArgumentList @(
            'test', $testProjectPath, '--configuration', $Configuration, '--no-build', '--nologo',
            '--results-directory', $logsDir,
            '--logger', 'console;verbosity=normal',
            '--logger', "trx;LogFileName=$trxName")
        $testSeconds = [int] ((Get-Date) - $testStartedAt).TotalSeconds
        if (-not [string]::IsNullOrWhiteSpace($test.Text)) {
            Write-Host $test.Text.TrimEnd()
        }

        $testExitCode = $test.ExitCode
        Add-Summary "test exit:     $testExitCode after $testSeconds s"

        if ($testExitCode -ne 0) {
            $exitCode = $testExitCode
        }
    }
}
catch {
    $exitCode = 1
    Add-Summary "failure:       $($_.Exception.Message)"
}
finally {
    if ($locked) {
        try {
            if (Test-Path -LiteralPath $worktreePath) {
                [void] (Invoke-Git -ArgumentList @('-C', $root, 'worktree', 'remove', '--force', $worktreePath))
                if (Test-Path -LiteralPath $worktreePath) {
                    Remove-Item -LiteralPath $worktreePath -Recurse -Force -ErrorAction SilentlyContinue
                }

                [void] (Invoke-Git -ArgumentList @('-C', $root, 'worktree', 'prune'))
            }
        }
        catch {
            Write-Host "cleanup warning: $($_.Exception.Message)"
        }
        finally {
            if ($null -ne $lockHandle) {
                $lockHandle.Dispose()
                $lockHandle = $null
            }
        }
    }
}

Write-Section 'summary'
Add-Summary "result:        $(if ($exitCode -eq 0) { 'SUCCESS' } else { 'FAILED' })"
if ($exitCode -ne 0) {
    Add-Summary "exit code:     $exitCode"
}

Add-Summary "elapsed:       $([int] ((Get-Date) - $overallStarted).TotalSeconds) s"

if (Test-Path -LiteralPath $buildLog) {
    Add-Summary "build log:     $buildLog"
}
else {
    Add-Summary 'build log:     none (build did not run)'
}

if ($SkipTests) {
    Add-Summary 'test log:      skipped'
}
elseif (Test-Path -LiteralPath $testLog) {
    Add-Summary "test log:      $testLog"
}
elseif ($testStarted) {
    Add-Summary 'test log:      none (test run did not complete)'
}
elseif (Test-Path -LiteralPath $buildLog) {
    Add-Summary 'test log:      none (build failed before tests)'
}
else {
    Add-Summary 'test log:      none (build did not run)'
}

if (-not $SkipTests -and (Test-Path -LiteralPath $trxPath)) {
    Add-Summary "results file:  $trxPath"
}

if ($null -ne $buildExitCode -and $buildExitCode -ne 0 -and (Test-Path -LiteralPath $buildLog)) {
    $errorLines = Select-String -Path $buildLog -Pattern 'error\s+[A-Z]+\d+|error\s*:' | Select-Object -First 30
    if ($errorLines) {
        Add-Summary 'build errors:'
        foreach ($line in $errorLines) {
            Add-Summary "  $($line.Line.Trim())"
        }
    }
    else {
        Add-Summary 'last build log lines:'
        foreach ($line in (Get-LogTail -LogPath $buildLog)) {
            Add-Summary "  $line"
        }
    }
}

if ($null -ne $testExitCode -and $testExitCode -ne 0 -and (Test-Path -LiteralPath $testLog)) {
    $failedTests = @(Get-FailedTestNames -TrxPath $trxPath -ConsoleLogPath $testLog)
    if ($failedTests.Count -gt 0) {
        Add-Summary 'failed tests:'
        foreach ($failedTest in $failedTests) {
            Add-Summary "  $failedTest"
        }
    }
    else {
        Add-Summary 'last test log lines:'
        foreach ($line in (Get-LogTail -LogPath $testLog)) {
            Add-Summary "  $line"
        }
    }
}

if ($exitCode -eq 0) {
    Add-Summary "commit built:  $commit"
}

[System.IO.File]::WriteAllLines($summaryLog, $summaryLines, $utf8NoBom)
Write-Host "summary file:  $summaryLog"

exit $exitCode
