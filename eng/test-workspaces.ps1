using namespace System.Windows.Automation

<#
.SYNOPSIS
Checks toolbox navigation and the three HEVC presets on an interactive Windows desktop.
Pass the path to a disposable, extracted copy of the portable build.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $AppPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

function Wait-Element {
    param([string] $Name, [string] $Kind)

    $condition = [PropertyCondition]::new([AutomationElement]::NameProperty, $Name)
    $until = [datetime]::Now.AddSeconds(10)
    do {
        if ($app.HasExited) {
            throw "Application exited with code $($app.ExitCode)"
        }

        foreach ($item in $window.FindAll([TreeScope]::Descendants, $condition)) {
            if (!$Kind -or $item.Current.ControlType.ProgrammaticName -eq "ControlType.$Kind") {
                return $item
            }
        }
        Start-Sleep -Milliseconds 150
    } while ([datetime]::Now -lt $until)

    throw "Timed out waiting for $Kind '$Name'"
}

function Invoke-Element {
    param([AutomationElement] $Element)

    $pattern = $null
    if ($Element.TryGetCurrentPattern([InvokePattern]::Pattern, [ref]$pattern)) {
        $pattern.Invoke()
    }
    elseif ($Element.TryGetCurrentPattern([SelectionItemPattern]::Pattern, [ref]$pattern)) {
        $pattern.Select()
    }
    else {
        throw "Cannot activate '$($Element.Current.Name)'"
    }
    # Wait for the navigation animation before invoking the next control.
    Start-Sleep -Milliseconds 350
}

$path = (Resolve-Path -LiteralPath $AppPath).Path
$app = Start-Process -FilePath $path -WorkingDirectory (Split-Path $path) -PassThru
try {
    $until = [datetime]::Now.AddSeconds(60)
    do {
        Start-Sleep -Milliseconds 200
        $app.Refresh()
        if ($app.HasExited -or [datetime]::Now -gt $until) {
            throw "No main window for '$path'"
        }
    } while ($app.MainWindowHandle -eq [IntPtr]::Zero)
    $window = [AutomationElement]::FromHandle($app.MainWindowHandle)

    Invoke-Element (Wait-Element '工具箱' 'ListItem')
    foreach ($name in '视频截图', '音频拼接', '序列合成视频', '混流 / 解封装', '元数据编辑', '损坏修复') {
        $null = Wait-Element '多媒体工具箱' 'Text'
        Invoke-Element (Wait-Element $name 'Button')
        $back = Wait-Element '返回多媒体工具箱' 'Button'
        $null = Wait-Element $name 'Text'
        Invoke-Element $back
        $null = Wait-Element '多媒体工具箱' 'Text'
        Write-Output "PASS $name"
    }

    Invoke-Element (Wait-Element '视频' 'ListItem')
    Invoke-Element (Wait-Element '高效压缩' 'Button')
    $levels = [ordered]@{
        '均衡压缩' = '^(x265 · CRF 24|NVENC · CQ 23|QSV · ICQ 23|AMF · CQP 22)$'
        '画质优先' = '^(x265 · CRF 21|NVENC · CQ 20|QSV · ICQ 20|AMF · CQP 19)$'
        '体积优先' = '^(x265 · CRF 27|NVENC · CQ 26|QSV · ICQ 26|AMF · CQP 25)$'
    }
    $texts = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Text)
    foreach ($level in $levels.Keys) {
        $choice = Wait-Element $level 'RadioButton'
        if ($level -ne '均衡压缩') {
            Invoke-Element $choice
        }

        $until = [datetime]::Now.AddSeconds(5)
        do {
            Start-Sleep -Milliseconds 150
            $selection = $choice.GetCurrentPattern([SelectionItemPattern]::Pattern)
            $summary = $window.FindAll([TreeScope]::Descendants, $texts) |
                Where-Object { $_.Current.Name -match $levels[$level] } | Select-Object -First 1
            if ($selection.Current.IsSelected -and $summary) {
                break
            }
        } while ([datetime]::Now -lt $until)
        if (!$selection.Current.IsSelected -or !$summary) {
            throw "Missing selection or wrong encoder target for '$level'"
        }
        Write-Output "PASS $level $($summary.Current.Name)"
    }

    Invoke-Element (Wait-Element '按大小压缩' 'Button')
    $null = Wait-Element '目标大小（MB）'
    Invoke-Element (Wait-Element '高效压缩' 'Button')
    $again = Wait-Element '体积优先' 'RadioButton'
    if (!$again.GetCurrentPattern([SelectionItemPattern]::Pattern).Current.IsSelected) {
        throw 'Compression level lost after switching presets'
    }
    Invoke-Element (Wait-Element '撤销预设' 'Button')
    Write-Output 'PASS preset switching'
}
finally {
    if (!$app.HasExited) {
        $null = $app.CloseMainWindow()
        if (!$app.WaitForExit(5000)) {
            $app.Kill()
        }
    }
    $app.Dispose()
}
