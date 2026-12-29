<#
.SYNOPSIS
Captures a running LlmLauncher window through PrintWindow and records its UI Automation tree.

.DESCRIPTION
Targets one process by PID (never by process name), optionally invokes one button via
AutomationId, waits for a target window by AutomationId, optionally waits for another
AutomationId, then saves a PNG plus a JSON manifest and UIA tree. Fails on timeout,
PrintWindow failure, a blank image, or missing output. Start the target app from a
Medium-integrity copy (for example under C:\Temp); the repository's Low-integrity
tag can make PrintWindow return a blank capture.

.PARAMETER ProcessId
PID of the running LlmLauncher process.

.PARAMETER OutDir
Directory for <Name>.png, <Name>.json and <Name>.uia.json.

.PARAMETER Name
Output file base name (default: capture).

.PARAMETER WindowAutomationId
Optional AutomationId of the window to capture (for example Monitor.Window).
Without it, the process main window is captured.

.PARAMETER WaitAutomationId
Optional AutomationId that must exist under the captured window before capture.

.PARAMETER InvokeAutomationId
Optional button AutomationId under the main window to invoke before resolving
the capture target (for example Nav.Monitor or Monitor.OpenStandalone).

.PARAMETER TimeoutMs
Polling timeout for each wait (default: 10000).

.EXAMPLE
pwsh -NoProfile -File tools/ui-capture.ps1 -ProcessId 1234 -OutDir .temp/shots -Name main

.EXAMPLE
pwsh -NoProfile -File tools/ui-capture.ps1 -ProcessId 1234 -OutDir .temp/shots -Name monitor -InvokeAutomationId Monitor.OpenStandalone -WindowAutomationId Monitor.Window
#>
#requires -Version 7.0

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][int]$ProcessId,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$Name = 'capture',
    [string]$WindowAutomationId = '',
    [string]$WaitAutomationId = '',
    [string]$InvokeAutomationId = '',
    [ValidateRange(100, 120000)][int]$TimeoutMs = 10000
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if ($Name -notmatch '^[A-Za-z0-9._-]+$') {
    throw "Name must contain only letters, digits, dot, underscore, or hyphen: $Name"
}

$stage = 'init'
$result = [ordered]@{
    schemaVersion = 1
    ok = $false
    processId = $ProcessId
    windowAutomationId = if ([string]::IsNullOrWhiteSpace($WindowAutomationId)) { $null } else { $WindowAutomationId }
    windowHandle = $null
    windowName = $null
    windowControlType = $null
    screenshot = $null
    manifest = $null
    uiaJson = $null
    width = 0
    height = 0
    sha256 = $null
    uiaNodeCount = 0
    waitAutomationId = $null
    invokeAutomationId = $null
    waitMs = 0
    capturedAtUtc = $null
    error = $null
}

try {
    if (-not ('LlmUiCaptureNative' -as [type])) {
        Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class LlmUiCaptureNative {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
    }
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    Add-Type -AssemblyName System.Drawing

    $stage = 'resolve-process'
    $process = Get-Process -Id $ProcessId -ErrorAction Stop
    if ($process.HasExited) { throw "Process $ProcessId has exited." }

    $outFull = [IO.Path]::GetFullPath($OutDir)
    $null = New-Item -ItemType Directory -Path $outFull -Force
    $pngPath = Join-Path $outFull ($Name + '.png')
    $manifestPath = Join-Path $outFull ($Name + '.json')
    $uiaPath = Join-Path $outFull ($Name + '.uia.json')

    function Wait-MainWindowHandle {
        param([Diagnostics.Process]$Process, [int]$Timeout)
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while ($watch.ElapsedMilliseconds -lt $Timeout) {
            if ($Process.HasExited) { throw "Process $($Process.Id) exited while waiting for its main window." }
            $Process.Refresh()
            if ($Process.MainWindowHandle -ne [IntPtr]::Zero) { return $Process.MainWindowHandle }
            Start-Sleep -Milliseconds 100
        }
        throw "Timed out after $Timeout ms waiting for the main window of PID $($Process.Id)."
    }

    function Wait-DescendantById {
        param([IntPtr]$RootHandle, [Diagnostics.Process]$Process, [string]$AutomationId, [int]$Timeout)
        $condition = New-Object System.Windows.Automation.PropertyCondition -ArgumentList @(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
            $AutomationId
        )
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $lastError = $null
        while ($watch.ElapsedMilliseconds -lt $Timeout) {
            if ($Process.HasExited) { throw "Process $($Process.Id) exited while waiting for AutomationId=$AutomationId." }
            try {
                $root = [System.Windows.Automation.AutomationElement]::FromHandle($RootHandle)
                $found = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
                if ($null -ne $found) {
                    return [pscustomobject]@{ element = $found; waitMs = [int]$watch.ElapsedMilliseconds }
                }
            }
            catch { $lastError = $_ }
            Start-Sleep -Milliseconds 100
        }
        $detail = if ($null -ne $lastError) { " Last UI Automation error: $($lastError.Exception.Message)" } else { '' }
        throw "Timed out after $Timeout ms waiting for AutomationId=$AutomationId.$detail"
    }

    function Wait-TopLevelWindowById {
        param([int]$TargetProcessId, [string]$AutomationId, [int]$Timeout)
        $processCondition = New-Object System.Windows.Automation.PropertyCondition -ArgumentList @(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty,
            $TargetProcessId
        )
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $lastError = $null
        while ($watch.ElapsedMilliseconds -lt $Timeout) {
            try {
                $elements = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
                    [System.Windows.Automation.TreeScope]::Descendants,
                    $processCondition)
                foreach ($element in $elements) {
                    try {
                        if ($element.Current.AutomationId -ne $AutomationId) { continue }
                        if ($element.Current.ControlType -ne [System.Windows.Automation.ControlType]::Window) { continue }
                        $handle = [IntPtr]$element.Current.NativeWindowHandle
                        if ($handle -eq [IntPtr]::Zero) { continue }
                        return [pscustomobject]@{ element = $element; handle = $handle; waitMs = [int]$watch.ElapsedMilliseconds }
                    }
                    catch { $lastError = $_ }
                }
            }
            catch { $lastError = $_ }
            if ($null -eq (Get-Process -Id $TargetProcessId -ErrorAction SilentlyContinue)) { throw "Process $TargetProcessId exited while waiting for window AutomationId=$AutomationId." }
            Start-Sleep -Milliseconds 100
        }
        $detail = if ($null -ne $lastError) { " Last UI Automation error: $($lastError.Exception.Message)" } else { '' }
        throw "Timed out after $Timeout ms waiting for window AutomationId=$AutomationId.$detail"
    }

    function Get-UiaTree {
        param([System.Windows.Automation.AutomationElement]$Root, [int]$MaxNodes = 400)
        $nodes = [System.Collections.Generic.List[object]]::new()
        $all = $Root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($element in $all) {
            if ($nodes.Count -ge $MaxNodes) { break }
            try {
                $c = $element.Current
                $r = $c.BoundingRectangle
                $nodes.Add([pscustomobject][ordered]@{
                    controlType = $c.ControlType.ProgrammaticName
                    name = $c.Name
                    automationId = $c.AutomationId
                    isEnabled = $c.IsEnabled
                    isOffscreen = $c.IsOffscreen
                    bounds = [pscustomobject][ordered]@{
                        x = [Math]::Round($r.X, 1)
                        y = [Math]::Round($r.Y, 1)
                        width = [Math]::Round($r.Width, 1)
                        height = [Math]::Round($r.Height, 1)
                    }
                })
            }
            catch {
                # The element can disappear between FindAll and Current; skip stale nodes.
            }
        }
        return $nodes.ToArray()
    }

    $stage = 'wait-main-window'
    $mainHandle = Wait-MainWindowHandle -Process $process -Timeout $TimeoutMs
    $mainRoot = [System.Windows.Automation.AutomationElement]::FromHandle($mainHandle)

    if (-not [string]::IsNullOrWhiteSpace($InvokeAutomationId)) {
        $stage = "invoke-$InvokeAutomationId"
        $invoked = Wait-DescendantById -RootHandle $mainHandle -Process $process -AutomationId $InvokeAutomationId -Timeout $TimeoutMs
        $pattern = $null
        if (-not $invoked.element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
            throw "AutomationId=$InvokeAutomationId does not expose InvokePattern."
        }
        ([System.Windows.Automation.InvokePattern]$pattern).Invoke()
        $result.invokeAutomationId = [pscustomobject][ordered]@{
            automationId = $InvokeAutomationId
            name = $invoked.element.Current.Name
            waitMs = $invoked.waitMs
        }
        Start-Sleep -Milliseconds 150
    }

    $stage = 'resolve-target-window'
    $targetHandle = $mainHandle
    $targetElement = $mainRoot
    if (-not [string]::IsNullOrWhiteSpace($WindowAutomationId)) {
        $target = Wait-TopLevelWindowById -TargetProcessId $ProcessId -AutomationId $WindowAutomationId -Timeout $TimeoutMs
        $targetHandle = $target.handle
        $targetElement = $target.element
        $result.waitMs = $target.waitMs
    }
    else {
        $result.waitMs = 0
    }

    if (-not [string]::IsNullOrWhiteSpace($WaitAutomationId)) {
        $stage = "wait-$WaitAutomationId"
        $waited = Wait-DescendantById -RootHandle $targetHandle -Process $process -AutomationId $WaitAutomationId -Timeout $TimeoutMs
        $result.waitAutomationId = [pscustomobject][ordered]@{
            automationId = $WaitAutomationId
            name = $waited.element.Current.Name
            waitMs = $waited.waitMs
        }
    }

    $stage = 'capture-window'
    $windowInfo = $targetElement.Current
    $result.windowHandle = $targetHandle.ToInt64()
    $result.windowName = $windowInfo.Name
    $result.windowControlType = $windowInfo.ControlType.ProgrammaticName

    $rect = New-Object LlmUiCaptureNative+RECT
    if (-not [LlmUiCaptureNative]::GetWindowRect($targetHandle, [ref]$rect)) {
        throw 'GetWindowRect failed for the target window handle.'
    }
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) {
        throw "Target window has invalid size $width x $height."
    }

    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $hdc = $graphics.GetHdc()
            try {
                $printed = [LlmUiCaptureNative]::PrintWindow($targetHandle, $hdc, 2)
            }
            finally {
                $graphics.ReleaseHdc($hdc)
            }
        }
        finally {
            $graphics.Dispose()
        }
        if (-not $printed) { throw 'PrintWindow returned false.' }

        $first = $bitmap.GetPixel(0, 0).ToArgb()
        $stepX = [Math]::Max(1, [int]($width / 32))
        $stepY = [Math]::Max(1, [int]($height / 32))
        $blank = $true
        for ($y = 0; $y -lt $height -and $blank; $y += $stepY) {
            for ($x = 0; $x -lt $width; $x += $stepX) {
                if ($bitmap.GetPixel($x, $y).ToArgb() -ne $first) {
                    $blank = $false
                    break
                }
            }
        }
        if ($blank) { throw 'Captured image is blank (all sampled pixels are identical).' }

        $bitmap.Save($pngPath, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $bitmap.Dispose()
    }

    $stage = 'dump-uia'
    $nodes = @(Get-UiaTree -Root $targetElement -MaxNodes 400)
    $uiaDocument = [pscustomobject][ordered]@{
        schemaVersion = 1
        processId = $ProcessId
        windowAutomationId = $result.windowAutomationId
        windowName = $result.windowName
        nodes = $nodes
    }
    [IO.File]::WriteAllText($uiaPath, (ConvertTo-Json -InputObject $uiaDocument -Depth 10), [Text.UTF8Encoding]::new($false))

    $sha = (Get-FileHash -LiteralPath $pngPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $result.screenshot = $pngPath
    $result.manifest = $manifestPath
    $result.uiaJson = $uiaPath
    $result.width = $width
    $result.height = $height
    $result.sha256 = $sha
    $result.uiaNodeCount = $nodes.Count
    $result.capturedAtUtc = [DateTime]::UtcNow.ToString('o', [Globalization.CultureInfo]::InvariantCulture)
    $result.ok = $true

    [IO.File]::WriteAllText($manifestPath, (ConvertTo-Json -InputObject $result -Depth 10), [Text.UTF8Encoding]::new($false))
    [Console]::Out.WriteLine((ConvertTo-Json -InputObject $result -Depth 10 -Compress))
    exit 0
}
catch {
    $result.ok = $false
    $result.error = [pscustomobject][ordered]@{
        stage = $stage
        type = $_.Exception.GetType().FullName
        message = $_.Exception.Message
    }
    [Console]::Error.WriteLine((ConvertTo-Json -InputObject $result -Depth 10 -Compress))
    exit 1
}
