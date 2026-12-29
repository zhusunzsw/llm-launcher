<#
.SYNOPSIS
Runs a repeatable Windows Release performance smoke test for LlmLauncher.

.DESCRIPTION
Copies the release directory containing -Exe into a unique directory under
the current user's temporary directory, starts only that copy, and records
working set, private memory, handle count, thread count, and process CPU.

The script switches to the monitor page via AutomationId Nav.Monitor, then
opens and closes the standalone monitor window (AutomationId
Monitor.OpenStandalone; window marker Monitor.Window) through UI Automation
for -Cycles rounds, asserts window-switch/idle-CPU/handle/thread thresholds,
and always tries to stop only the process it started.

The source release directory is never launched. The copied executable is
started with --state-root pointing at a temporary state directory inside the
temporary copy. Copied config.json and legacy runtime state files are removed
before launch so neither the source release nor the current user's
%LOCALAPPDATA%\LlmLauncher state is read or modified.

.PARAMETER Exe
Path to LlmLauncher.exe in a Windows Release directory.

.PARAMETER Cycles
Number of monitor-window open/close rounds. The default is 3.

.PARAMETER AsTable
Write one console table instead of JSON.

.PARAMETER MaxIdleCpuPercent
Maximum main-window idle CPU (percent of total system capacity). Default: 5.

.PARAMETER MaxHandleGrowth
Maximum handle growth from the idle baseline to the last closed-monitor sample. Default: 32.

.PARAMETER MaxThreadGrowth
Maximum thread growth from the idle baseline to the last closed-monitor sample. Default: 8.

.EXAMPLE
pwsh -NoProfile -File .\tools\perf-smoke.ps1 `
  -Exe .\artifacts\release-win-x64\LlmLauncher.exe -Cycles 3

.EXAMPLE
pwsh -NoProfile -File .\tools\perf-smoke.ps1 `
  -Exe .\artifacts\release-win-x64\LlmLauncher.exe -Cycles 20 -AsTable
#>
#requires -Version 7.0

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateNotNullOrEmpty()]
    [string]$Exe,

    [ValidateRange(1, 100)]
    [int]$Cycles = 3,

    [switch]$AsTable,

    [ValidateRange(0.0, 100.0)]
    [double]$MaxIdleCpuPercent = 5.0,

    [ValidateRange(0, 10000)]
    [int]$MaxHandleGrowth = 32,

    [ValidateRange(0, 1000)]
    [int]$MaxThreadGrowth = 8
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$MainWindowTimeoutMs = 30000
$AutomationTimeoutMs = 10000
$IdleSettleMs = 3000
$IdleCpuWindowMs = 3000
$StateSettleMs = 750
$StateCpuWindowMs = 1000

function Test-IsPathAtOrBelow {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Parent
    )

    $fullPath = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    $fullParent = [IO.Path]::GetFullPath($Parent).TrimEnd('\')
    if ([string]::Equals($fullPath, $fullParent, [StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }

    $prefix = $fullParent + '\'
    return $fullPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)
}

function Remove-SafeTempDirectory {
    param(
        [AllowNull()][string]$Path,
        [Parameter(Mandatory = $true)][string]$TempBase
    )

    $result = [pscustomobject][ordered]@{
        removed = $false
        existed = $false
        path = $Path
        error = $null
    }

    if ([string]::IsNullOrWhiteSpace($Path)) {
        return $result
    }

    try {
        $fullPath = [IO.Path]::GetFullPath($Path).TrimEnd('\')
        $fullBase = [IO.Path]::GetFullPath($TempBase).TrimEnd('\')
        $leaf = [IO.Path]::GetFileName($fullPath)

        if (-not $leaf.StartsWith('llm-launcher-perf-smoke-', [StringComparison]::OrdinalIgnoreCase) -or
            -not (Test-IsPathAtOrBelow -Path $fullPath -Parent $fullBase) -or
            [string]::Equals($fullPath, $fullBase, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to remove an unverified path: $fullPath"
        }

        $result.existed = [IO.Directory]::Exists($fullPath)
        if ($result.existed) {
            Remove-Item -LiteralPath $fullPath -Recurse -Force
        }
        $result.removed = -not [IO.Directory]::Exists($fullPath)
    }
    catch {
        $result.error = $_.Exception.Message
    }

    return $result
}

function Copy-ReleaseToTemp {
    param(
        [Parameter(Mandatory = $true)][string]$SourceExe,
        [Parameter(Mandatory = $true)][string]$TempBase
    )

    $sourceDir = [IO.Path]::GetDirectoryName($SourceExe)
    if ([string]::IsNullOrWhiteSpace($sourceDir) -or -not [IO.Directory]::Exists($sourceDir)) {
        throw "Release directory does not exist: $sourceDir"
    }

    $fullSourceDir = [IO.Path]::GetFullPath($sourceDir).TrimEnd('\')
    $fullTempBase = [IO.Path]::GetFullPath($TempBase).TrimEnd('\')
    if (Test-IsPathAtOrBelow -Path $fullTempBase -Parent $fullSourceDir) {
        throw "Refusing to copy because the temp directory is inside the release directory: $fullTempBase"
    }

    $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss', [Globalization.CultureInfo]::InvariantCulture)
    $token = [Guid]::NewGuid().ToString('N').Substring(0, 12)
    $tempRoot = Join-Path $fullTempBase ("llm-launcher-perf-smoke-{0}-{1}" -f $stamp, $token)
    $appDir = Join-Path $tempRoot 'app'
    $stateDir = Join-Path $tempRoot 'state'

    $null = New-Item -ItemType Directory -Path $appDir -Force
    $null = New-Item -ItemType Directory -Path $stateDir -Force

    try {
        foreach ($item in @(Get-ChildItem -LiteralPath $fullSourceDir -Force)) {
            Copy-Item -LiteralPath $item.FullName -Destination $appDir -Recurse -Force
        }

        $copiedExe = Join-Path $appDir ([IO.Path]::GetFileName($SourceExe))
        if (-not [IO.File]::Exists($copiedExe)) {
            throw "The release executable was not copied: $copiedExe"
        }

        $removedState = New-Object 'System.Collections.Generic.List[string]'
        $stateFiles = @(
            'config.json',
            'ui-state.json',
            'runtime-overrides.json',
            'runtime-overrides.json.bak',
            'runtime-overrides.json.lock',
            'bench-history.csv'
        )
        foreach ($name in $stateFiles) {
            $candidate = Join-Path $appDir $name
            if ([IO.File]::Exists($candidate)) {
                [IO.File]::Delete($candidate)
                $removedState.Add($name)
            }
        }

        return [pscustomobject][ordered]@{
            sourceDirectory = $fullSourceDir
            temporaryRoot = $tempRoot
            applicationDirectory = $appDir
            stateDirectory = $stateDir
            executable = $copiedExe
            configPresent = [IO.File]::Exists((Join-Path $appDir 'config.json'))
            removedRuntimeState = @($removedState)
        }
    }
    catch {
        $cleanup = Remove-SafeTempDirectory -Path $tempRoot -TempBase $fullTempBase
        if (-not $cleanup.removed) {
            throw ("$($_.Exception.Message) Temporary copy cleanup also failed at " +
                   "$tempRoot`: $($cleanup.error)")
        }
        throw
    }
}

function Wait-MainWindowHandle {
    param(
        [Parameter(Mandatory = $true)][Diagnostics.Process]$Process,
        [Parameter(Mandatory = $true)][int]$TimeoutMs
    )

    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $TimeoutMs) {
        if ($Process.HasExited) {
            throw "Application exited before creating a main window (exit code $($Process.ExitCode))."
        }

        $Process.Refresh()
        if ($Process.MainWindowHandle -ne [IntPtr]::Zero) {
            return [pscustomobject][ordered]@{
                handle = $Process.MainWindowHandle
                title = $Process.MainWindowTitle
                waitMs = [int]$watch.ElapsedMilliseconds
            }
        }

        Start-Sleep -Milliseconds 100
    }

    throw "Timed out after $TimeoutMs ms waiting for the main window."
}

function Wait-AutomationButton {
    param(
        [Parameter(Mandatory = $true)][IntPtr]$WindowHandle,
        [Parameter(Mandatory = $true)][Diagnostics.Process]$Process,
        [Parameter(Mandatory = $true)][string]$AutomationId,
        [Parameter(Mandatory = $true)][int]$TimeoutMs
    )

    $condition = New-Object System.Windows.Automation.PropertyCondition -ArgumentList @(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        $AutomationId
    )
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $lastError = $null

    while ($watch.ElapsedMilliseconds -lt $TimeoutMs) {
        if ($Process.HasExited) {
            throw "Application exited while waiting for AutomationId=$AutomationId."
        }

        try {
            $root = [System.Windows.Automation.AutomationElement]::FromHandle($WindowHandle)
            $element = $root.FindFirst(
                [System.Windows.Automation.TreeScope]::Descendants,
                $condition)
            if ($null -ne $element) {
                if ($element.Current.ControlType -ne [System.Windows.Automation.ControlType]::Button) {
                    throw "AutomationId=$AutomationId exists but is not a Button."
                }

                return [pscustomobject][ordered]@{
                    element = $element
                    name = $element.Current.Name
                    waitMs = [int]$watch.ElapsedMilliseconds
                }
            }
        }
        catch {
            $lastError = $_
            if ($_.Exception.Message -like "*is not a Button*") {
                throw
            }
        }

        Start-Sleep -Milliseconds 100
    }

    $detail = ''
    if ($null -ne $lastError) {
        $detail = " Last UI Automation error: $($lastError.Exception.Message)"
    }
    throw "Timed out after $TimeoutMs ms waiting for AutomationId=$AutomationId.$detail"
}

function Find-MonitorWindowElement {
    param(
        [Parameter(Mandatory = $true)][int]$ProcessId,
        [Parameter(Mandatory = $true)][IntPtr]$MainWindowHandle
    )

    $processCondition = New-Object System.Windows.Automation.PropertyCondition -ArgumentList @(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty,
        $ProcessId
    )
    $windows = @(
        [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
            [System.Windows.Automation.TreeScope]::Descendants,
            $processCondition)
    )

    foreach ($window in $windows) {
        try {
            if ($window.Current.ControlType -ne [System.Windows.Automation.ControlType]::Window) {
                continue
            }

            $handle = [IntPtr]$window.Current.NativeWindowHandle
            if ($handle.ToInt64() -eq $MainWindowHandle.ToInt64()) {
                continue
            }

            if ($window.Current.AutomationId -eq 'Monitor.Window') {
                return $window
            }
        }
        catch {
            # A window may disappear between FindAll and Current. Keep polling.
        }
    }

    return $null
}

function Wait-MonitorWindow {
    param(
        [Parameter(Mandatory = $true)][Diagnostics.Process]$Process,
        [Parameter(Mandatory = $true)][IntPtr]$MainWindowHandle,
        [Parameter(Mandatory = $true)][int]$TimeoutMs
    )

    $watch = [Diagnostics.Stopwatch]::StartNew()
    $lastError = $null
    while ($watch.ElapsedMilliseconds -lt $TimeoutMs) {
        if ($Process.HasExited) {
            throw "Application exited while waiting for the monitor window."
        }

        try {
            $window = Find-MonitorWindowElement -ProcessId $Process.Id -MainWindowHandle $MainWindowHandle
            if ($null -ne $window) {
                return [pscustomobject][ordered]@{
                    element = $window
                    name = $window.Current.Name
                    handle = [IntPtr]$window.Current.NativeWindowHandle
                    waitMs = [int]$watch.ElapsedMilliseconds
                }
            }
        }
        catch {
            $lastError = $_
        }

        Start-Sleep -Milliseconds 100
    }

    $detail = ''
    if ($null -ne $lastError) {
        $detail = " Last UI Automation error: $($lastError.Exception.Message)"
    }
    throw "Timed out after $TimeoutMs ms waiting for the monitor window.$detail"
}

function Wait-MonitorWindowClosed {
    param(
        [Parameter(Mandatory = $true)][Diagnostics.Process]$Process,
        [Parameter(Mandatory = $true)][IntPtr]$MainWindowHandle,
        [Parameter(Mandatory = $true)][int]$TimeoutMs
    )

    $watch = [Diagnostics.Stopwatch]::StartNew()
    $lastError = $null
    while ($watch.ElapsedMilliseconds -lt $TimeoutMs) {
        if ($Process.HasExited) {
            throw "Application exited while the monitor window was closing."
        }

        try {
            $window = Find-MonitorWindowElement -ProcessId $Process.Id -MainWindowHandle $MainWindowHandle
            if ($null -eq $window) {
                return [int]$watch.ElapsedMilliseconds
            }
        }
        catch {
            $lastError = $_
        }

        Start-Sleep -Milliseconds 100
    }

    $detail = ''
    if ($null -ne $lastError) {
        $detail = " Last UI Automation error: $($lastError.Exception.Message)"
    }
    throw "Timed out after $TimeoutMs ms waiting for the monitor window to close.$detail"
}

function Invoke-AutomationButton {
    param([Parameter(Mandatory = $true)][object]$Element)

    $pattern = $null
    if (-not $Element.TryGetCurrentPattern(
            [System.Windows.Automation.InvokePattern]::Pattern,
            [ref]$pattern)) {
        throw 'The target automation element does not expose InvokePattern.'
    }
    ([System.Windows.Automation.InvokePattern]$pattern).Invoke()
}

function Close-AutomationWindow {
    param([Parameter(Mandatory = $true)][object]$Element)

    $pattern = $null
    if (-not $Element.TryGetCurrentPattern(
            [System.Windows.Automation.WindowPattern]::Pattern,
            [ref]$pattern)) {
        throw 'The monitor window does not expose WindowPattern.'
    }
    ([System.Windows.Automation.WindowPattern]$pattern).Close()
}

function Measure-ProcessCpuPercent {
    param(
        [Parameter(Mandatory = $true)][Diagnostics.Process]$Process,
        [Parameter(Mandatory = $true)][int]$DurationMs
    )

    $Process.Refresh()
    if ($Process.HasExited) {
        throw 'Application exited before CPU sampling started.'
    }

    $cpuBefore = $Process.TotalProcessorTime
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $DurationMs) {
        if ($Process.HasExited) {
            throw 'Application exited during CPU sampling.'
        }

        $remaining = $DurationMs - [int]$watch.ElapsedMilliseconds
        $sleepMs = [Math]::Min(100, [Math]::Max(1, $remaining))
        Start-Sleep -Milliseconds $sleepMs
    }

    $Process.Refresh()
    if ($Process.HasExited) {
        throw 'Application exited during CPU sampling.'
    }

    $cpuAfter = $Process.TotalProcessorTime
    $elapsedMs = $watch.Elapsed.TotalMilliseconds
    if ($elapsedMs -le 0) {
        return 0.0
    }

    $capacityMs = $elapsedMs * [Environment]::ProcessorCount
    $percent = (($cpuAfter - $cpuBefore).TotalMilliseconds / $capacityMs) * 100.0
    return [Math]::Round($percent, 3)
}

function Get-MetricSample {
    param(
        [Parameter(Mandatory = $true)][Diagnostics.Process]$Process,
        [Parameter(Mandatory = $true)][string]$Stage,
        [Parameter(Mandatory = $true)][int]$Cycle,
        [Parameter(Mandatory = $true)][int]$CpuWindowMs,
        [Parameter(Mandatory = $true)][bool]$Idle
    )

    $cpuPercent = Measure-ProcessCpuPercent -Process $Process -DurationMs $CpuWindowMs
    $Process.Refresh()
    if ($Process.HasExited) {
        throw "Application exited before the $Stage metric sample completed."
    }

    $workingSet = [long]$Process.WorkingSet64
    $privateMemory = [long]$Process.PrivateMemorySize64
    return [pscustomobject][ordered]@{
        stage = $Stage
        cycle = $Cycle
        idle = $Idle
        sampledAtUtc = [DateTime]::UtcNow.ToString('o', [Globalization.CultureInfo]::InvariantCulture)
        workingSetBytes = $workingSet
        workingSetMiB = [Math]::Round($workingSet / 1MB, 2)
        privateMemoryBytes = $privateMemory
        privateMemoryMiB = [Math]::Round($privateMemory / 1MB, 2)
        handleCount = [int]$Process.HandleCount
        threadCount = [int]$Process.Threads.Count
        cpuPercentOfSystem = $cpuPercent
        cpuSampleMs = $CpuWindowMs
    }
}

function Stop-LaunchedProcessSafely {
    param(
        [AllowNull()][Diagnostics.Process]$Process,
        [AllowNull()][string]$ExpectedExe,
        [AllowNull()][Nullable[DateTime]]$ExpectedStartTime
    )

    $result = [pscustomobject][ordered]@{
        attempted = $false
        processId = $null
        wasRunning = $false
        forced = $false
        taskkillExitCode = $null
        exitCode = $null
        launchedProcessStillRunning = $false
        error = $null
    }

    if ($null -eq $Process) {
        return $result
    }

    $result.processId = $Process.Id
    $result.attempted = $true

    try {
        $Process.Refresh()
        if ($Process.HasExited) {
            try { $result.exitCode = $Process.ExitCode } catch { }
            return $result
        }

        $result.wasRunning = $true
        if ([string]::IsNullOrWhiteSpace($ExpectedExe) -or $null -eq $ExpectedStartTime) {
            throw 'Launched process identity was not captured; refusing to kill it.'
        }

        $live = Get-Process -Id $Process.Id -ErrorAction Stop
        if ($live.HasExited) {
            $result.wasRunning = $false
            try { $result.exitCode = $live.ExitCode } catch { }
            return $result
        }

        $livePath = [IO.Path]::GetFullPath($live.Path)
        $expectedPath = [IO.Path]::GetFullPath($ExpectedExe)
        if (-not [string]::Equals($livePath, $expectedPath, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Process path changed; refusing to kill PID $($live.Id): $livePath"
        }

        [DateTime]$expectedStart = $ExpectedStartTime
        $startDelta = [Math]::Abs(($live.StartTime - $expectedStart).TotalSeconds)
        if ($startDelta -gt 2) {
            throw "Process start time changed; refusing to kill PID $($live.Id)."
        }

        $taskkillPath = Join-Path $env:SystemRoot 'System32\taskkill.exe'
        if (-not [IO.File]::Exists($taskkillPath)) {
            throw "taskkill.exe was not found at $taskkillPath"
        }

        $taskkillOutput = & $taskkillPath /PID $live.Id /T /F 2>&1
        $result.taskkillExitCode = $LASTEXITCODE
        if (-not $live.WaitForExit(5000)) {
            $live.Refresh()
        }

        if (-not $live.HasExited) {
            $result.launchedProcessStillRunning = $true
            $taskkillDetail = (@($taskkillOutput) -join ' ').Trim()
            throw ("taskkill returned $($result.taskkillExitCode) but the launched process " +
                   "is still running. Output: $taskkillDetail")
        }

        $result.forced = $true
        try { $result.exitCode = $live.ExitCode } catch { }
    }
    catch {
        $result.error = $_.Exception.Message
        try {
            $Process.Refresh()
            $result.launchedProcessStillRunning = -not $Process.HasExited
            if ($Process.HasExited) {
                try { $result.exitCode = $Process.ExitCode } catch { }
                $result.error = $null
            }
        }
        catch {
            # The process may have exited while the verification exception was handled.
        }
    }

    return $result
}

function Get-ErrorDiagnostic {
    param([Parameter(Mandatory = $true)]$ErrorRecord)

    $inner = $ErrorRecord.Exception.InnerException
    $innerMessage = $null
    if ($null -ne $inner) {
        $innerMessage = $inner.Message
    }

    return [pscustomobject][ordered]@{
        type = $ErrorRecord.Exception.GetType().FullName
        message = $ErrorRecord.Exception.Message
        innerType = if ($null -ne $inner) { $inner.GetType().FullName } else { $null }
        innerMessage = $innerMessage
        fullyQualifiedErrorId = $ErrorRecord.FullyQualifiedErrorId
        position = $ErrorRecord.InvocationInfo.PositionMessage
        scriptStackTrace = $ErrorRecord.ScriptStackTrace
    }
}

function Get-CleanupDiagnostic {
    param([Parameter(Mandatory = $true)][string]$Message)

    return [pscustomobject][ordered]@{
        type = 'PerformanceSmokeCleanupFailure'
        message = $Message
        innerType = $null
        innerMessage = $null
        fullyQualifiedErrorId = 'PerformanceSmokeCleanupFailure'
        position = $null
        scriptStackTrace = $null
    }
}

function Get-AssertionDiagnostic {
    param([Parameter(Mandatory = $true)][string]$Message)

    return [pscustomobject][ordered]@{
        type = 'PerformanceSmokeAssertionFailure'
        message = $Message
        innerType = $null
        innerMessage = $null
        fullyQualifiedErrorId = 'PerformanceSmokeAssertionFailure'
        position = $null
        scriptStackTrace = $null
    }
}

function Write-MetricTable {
    param([Parameter(Mandatory = $true)]$Result)

    $rows = New-Object 'System.Collections.Generic.List[object]'
    if ($null -ne $Result.baseline) {
        $rows.Add([pscustomobject][ordered]@{
            Stage = $Result.baseline.stage
            Cycle = $Result.baseline.cycle
            WorkingSetMiB = $Result.baseline.workingSetMiB
            PrivateMiB = $Result.baseline.privateMemoryMiB
            Handles = $Result.baseline.handleCount
            Threads = $Result.baseline.threadCount
            CpuPercentOfSystem = $Result.baseline.cpuPercentOfSystem
        })
    }

    foreach ($round in $Result.rounds) {
        $rows.Add([pscustomobject][ordered]@{
            Stage = $round.monitorOpen.stage
            Cycle = $round.cycle
            WorkingSetMiB = $round.monitorOpen.workingSetMiB
            PrivateMiB = $round.monitorOpen.privateMemoryMiB
            Handles = $round.monitorOpen.handleCount
            Threads = $round.monitorOpen.threadCount
            CpuPercentOfSystem = $round.monitorOpen.cpuPercentOfSystem
        })
        $rows.Add([pscustomobject][ordered]@{
            Stage = $round.monitorClosed.stage
            Cycle = $round.cycle
            WorkingSetMiB = $round.monitorClosed.workingSetMiB
            PrivateMiB = $round.monitorClosed.privateMemoryMiB
            Handles = $round.monitorClosed.handleCount
            Threads = $round.monitorClosed.threadCount
            CpuPercentOfSystem = $round.monitorClosed.cpuPercentOfSystem
        })
    }

    $rows | Format-Table -AutoSize
}

$tempBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$rounds = New-Object 'System.Collections.Generic.List[object]'
$result = [pscustomobject][ordered]@{
    schemaVersion = 3
    status = 'running'
    startedAtUtc = [DateTime]::UtcNow.ToString('o', [Globalization.CultureInfo]::InvariantCulture)
    finishedAtUtc = $null
    sourceExe = $Exe
    cycles = $Cycles
    outputFormat = if ($AsTable) { 'table' } else { 'json' }
    copy = $null
    processId = $null
    mainWindow = $null
    monitorPageButton = $null
    openWindowButton = $null
    stateRoot = $null
    thresholds = [pscustomobject][ordered]@{
        maxIdleCpuPercent = $MaxIdleCpuPercent
        maxHandleGrowth = $MaxHandleGrowth
        maxThreadGrowth = $MaxThreadGrowth
    }
    baseline = $null
    rounds = $rounds
    assertions = $null
    cleanup = $null
    failureStage = $null
    error = $null
}

$stage = 'resolve-exe'
$failure = $null
$launchedProcess = $null
$launchedStartTime = $null
$copy = $null
$tempRoot = $null

try {
    $sourceExe = [IO.Path]::GetFullPath($Exe)
    if (-not [IO.File]::Exists($sourceExe)) {
        throw "Executable does not exist: $sourceExe"
    }
    if ([IO.Path]::GetExtension($sourceExe) -ine '.exe') {
        throw "Executable path must end in .exe: $sourceExe"
    }
    $result.sourceExe = $sourceExe

    $stage = 'copy-release'
    $copy = Copy-ReleaseToTemp -SourceExe $sourceExe -TempBase $tempBase
    $tempRoot = $copy.temporaryRoot
    $result.copy = $copy

    $stage = 'start-process'
    $launchedProcess = Start-Process `
        -FilePath $copy.executable `
        -WorkingDirectory $copy.applicationDirectory `
        -ArgumentList @('--state-root', ('"' + $copy.stateDirectory + '"')) `
        -PassThru
    $launchedProcess.Refresh()
    if ($launchedProcess.HasExited) {
        throw "Application exited during startup (exit code $($launchedProcess.ExitCode))."
    }
    $launchedStartTime = $launchedProcess.StartTime
    $result.processId = $launchedProcess.Id

    $stage = 'wait-main-window'
    $mainWindow = Wait-MainWindowHandle -Process $launchedProcess -TimeoutMs $MainWindowTimeoutMs
    $result.mainWindow = $mainWindow

    $stage = 'load-ui-automation'
    $null = Add-Type -AssemblyName UIAutomationClient
    $null = Add-Type -AssemblyName UIAutomationTypes

    $stage = 'find-monitor-page-button'
    $monitorPageButton = Wait-AutomationButton `
        -WindowHandle $mainWindow.handle `
        -Process $launchedProcess `
        -AutomationId 'Nav.Monitor' `
        -TimeoutMs $AutomationTimeoutMs
    $result.monitorPageButton = [pscustomobject][ordered]@{
        automationId = 'Nav.Monitor'
        name = $monitorPageButton.name
        waitMs = $monitorPageButton.waitMs
    }

    $stage = 'switch-to-monitor-page'
    Invoke-AutomationButton -Element $monitorPageButton.element

    $stage = 'find-open-window-button'
    $openWindowButton = Wait-AutomationButton `
        -WindowHandle $mainWindow.handle `
        -Process $launchedProcess `
        -AutomationId 'Monitor.OpenStandalone' `
        -TimeoutMs $AutomationTimeoutMs
    $result.openWindowButton = [pscustomobject][ordered]@{
        automationId = 'Monitor.OpenStandalone'
        name = $openWindowButton.name
        waitMs = $openWindowButton.waitMs
    }

    $stage = 'settle-main-window'
    Start-Sleep -Milliseconds $IdleSettleMs

    $stage = 'sample-main-window'
    $result.baseline = Get-MetricSample `
        -Process $launchedProcess `
        -Stage 'main-idle' `
        -Cycle 0 `
        -CpuWindowMs $IdleCpuWindowMs `
        -Idle $true

    for ($cycle = 1; $cycle -le $Cycles; $cycle++) {
        $stage = "find-open-window-button-$cycle"
        $openWindowButton = Wait-AutomationButton `
            -WindowHandle $mainWindow.handle `
            -Process $launchedProcess `
            -AutomationId 'Monitor.OpenStandalone' `
            -TimeoutMs $AutomationTimeoutMs

        $stage = "invoke-monitor-open-$cycle"
        Invoke-AutomationButton -Element $openWindowButton.element

        $stage = "wait-monitor-open-$cycle"
        $monitor = Wait-MonitorWindow `
            -Process $launchedProcess `
            -MainWindowHandle $mainWindow.handle `
            -TimeoutMs $AutomationTimeoutMs

        $stage = "settle-monitor-open-$cycle"
        Start-Sleep -Milliseconds $StateSettleMs

        $stage = "sample-monitor-open-$cycle"
        $openSample = Get-MetricSample `
            -Process $launchedProcess `
            -Stage 'monitor-open' `
            -Cycle $cycle `
            -CpuWindowMs $StateCpuWindowMs `
            -Idle $false

        $stage = "close-monitor-$cycle"
        Close-AutomationWindow -Element $monitor.element
        $closeWaitMs = Wait-MonitorWindowClosed `
            -Process $launchedProcess `
            -MainWindowHandle $mainWindow.handle `
            -TimeoutMs $AutomationTimeoutMs

        $stage = "settle-monitor-closed-$cycle"
        Start-Sleep -Milliseconds $StateSettleMs

        $stage = "sample-monitor-closed-$cycle"
        $closedSample = Get-MetricSample `
            -Process $launchedProcess `
            -Stage 'monitor-closed' `
            -Cycle $cycle `
            -CpuWindowMs $StateCpuWindowMs `
            -Idle $true

        $rounds.Add([pscustomobject][ordered]@{
            cycle = $cycle
            buttonAutomationId = 'Monitor.OpenStandalone'
            monitorWindowName = $monitor.name
            monitorWindowAutomationId = 'Monitor.Window'
            monitorWindowHandle = $monitor.handle.ToInt64()
            monitorOpenWaitMs = $monitor.waitMs
            monitorCloseWaitMs = $closeWaitMs
            monitorOpen = $openSample
            monitorClosed = $closedSample
        })
    }
}
catch {
    $failure = $_
    $result.failureStage = $stage
}
finally {
    $processCleanup = Stop-LaunchedProcessSafely `
        -Process $launchedProcess `
        -ExpectedExe $(if ($null -ne $copy) { $copy.executable } else { $null }) `
        -ExpectedStartTime $launchedStartTime

    if ($null -ne $copy) {
        $result.stateRoot = [pscustomobject][ordered]@{
            path = $copy.stateDirectory
            configGenerated = [IO.File]::Exists((Join-Path $copy.stateDirectory 'config.json'))
            appConfigAbsent = -not [IO.File]::Exists((Join-Path $copy.applicationDirectory 'config.json'))
        }
    }

    $tempCleanup = $null
    if ($processCleanup.launchedProcessStillRunning) {
        $tempCleanup = [pscustomobject][ordered]@{
            removed = $false
            existed = [IO.Directory]::Exists($tempRoot)
            path = $tempRoot
            error = 'Skipped because the launched process is still running.'
        }
    }
    else {
        $tempCleanup = Remove-SafeTempDirectory -Path $tempRoot -TempBase $tempBase
    }

    $result.cleanup = [pscustomobject][ordered]@{
        process = $processCleanup
        temporaryCopy = $tempCleanup
    }
    $result.finishedAtUtc = [DateTime]::UtcNow.ToString('o', [Globalization.CultureInfo]::InvariantCulture)
}

if ($null -ne $failure) {
    $result.status = 'failed'
    $result.error = Get-ErrorDiagnostic -ErrorRecord $failure
}
elseif ($null -ne $result.cleanup.process.error -or
        $result.cleanup.process.launchedProcessStillRunning -or
        ($result.cleanup.temporaryCopy.existed -and -not $result.cleanup.temporaryCopy.removed)) {
    $cleanupMessages = New-Object 'System.Collections.Generic.List[string]'
    if ($null -ne $result.cleanup.process.error) {
        $cleanupMessages.Add("Process cleanup: $($result.cleanup.process.error)")
    }
    if ($result.cleanup.process.launchedProcessStillRunning) {
        $cleanupMessages.Add(
            "Process $($result.cleanup.process.processId) is still running; temporary copy was retained.")
    }
    if ($result.cleanup.temporaryCopy.existed -and -not $result.cleanup.temporaryCopy.removed) {
        $cleanupMessages.Add("Temporary copy cleanup: $($result.cleanup.temporaryCopy.error)")
    }

    $result.status = 'failed'
    $result.failureStage = 'cleanup'
    $result.error = Get-CleanupDiagnostic -Message (@($cleanupMessages) -join ' ')
}

if ($result.status -ne 'failed') {
    $roundsArray = $rounds.ToArray()
    $switchFailed = $roundsArray.Count -ne $Cycles
    foreach ($round in $roundsArray) {
        if ($round.monitorWindowAutomationId -ne 'Monitor.Window' -or
            [long]$round.monitorWindowHandle -le 0 -or
            $round.monitorOpenWaitMs -lt 0 -or
            $round.monitorCloseWaitMs -lt 0) {
            $switchFailed = $true
        }
    }

    $idleCpu = [double]$result.baseline.cpuPercentOfSystem
    $lastRound = $roundsArray[$roundsArray.Count - 1]
    $handleGrowth = [int]$lastRound.monitorClosed.handleCount - [int]$result.baseline.handleCount
    $threadGrowth = [int]$lastRound.monitorClosed.threadCount - [int]$result.baseline.threadCount
    $checks = @(
        [pscustomobject][ordered]@{
            name = 'window-switches'
            actual = $roundsArray.Count
            limit = $Cycles
            unit = 'rounds'
            passed = -not $switchFailed
        },
        [pscustomobject][ordered]@{
            name = 'idle-cpu'
            actual = $idleCpu
            limit = $MaxIdleCpuPercent
            unit = 'percent'
            passed = $idleCpu -le $MaxIdleCpuPercent
        },
        [pscustomobject][ordered]@{
            name = 'handle-growth'
            actual = $handleGrowth
            limit = $MaxHandleGrowth
            unit = 'handles'
            passed = $handleGrowth -le $MaxHandleGrowth
        },
        [pscustomobject][ordered]@{
            name = 'thread-growth'
            actual = $threadGrowth
            limit = $MaxThreadGrowth
            unit = 'threads'
            passed = $threadGrowth -le $MaxThreadGrowth
        }
    )
    $assertionsPassed = (@($checks | Where-Object { -not $_.passed }).Count -eq 0)
    $result.assertions = [pscustomobject][ordered]@{
        passed = $assertionsPassed
        checks = $checks
    }
    if (-not $assertionsPassed) {
        $failedDetail = (@($checks | Where-Object { -not $_.passed } | ForEach-Object {
            "$($_.name): actual=$($_.actual), limit=$($_.limit) $($_.unit)"
        }) -join '; ')
        $result.status = 'failed'
        $result.failureStage = 'assertions'
        $result.error = Get-AssertionDiagnostic -Message $failedDetail
    }
}

if ($result.status -eq 'failed') {
    $diagnosticJson = ConvertTo-Json -InputObject $result -Depth 10
    [Console]::Error.WriteLine($diagnosticJson)
    exit 1
}

$result.status = 'ok'
if ($AsTable) {
    Write-MetricTable -Result $result
}
else {
    ConvertTo-Json -InputObject $result -Depth 10
}
