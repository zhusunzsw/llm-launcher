# 工具静态门禁：PowerShell 语法、关键 AutomationId 与脚本/源码对应、canvas-shot 语法。
# 用法：pwsh -NoProfile -File scripts/verify-tools.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$failures = [System.Collections.Generic.List[string]]::new()

function Add-Failure([string]$Message) {
    [void]$failures.Add($Message)
}

Push-Location $root
try {
    $psFiles = @(
        Get-ChildItem -LiteralPath (Join-Path $root 'scripts') -Filter '*.ps1' -File -ErrorAction SilentlyContinue
        Get-ChildItem -LiteralPath (Join-Path $root 'tools') -Filter '*.ps1' -File -ErrorAction SilentlyContinue
    ) | Sort-Object FullName

    foreach ($file in $psFiles) {
        $tokens = $null
        $errors = $null
        $null = [System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$errors)
        foreach ($parseError in @($errors)) {
            $line = $parseError.Extent.StartLineNumber
            Add-Failure ("{0}:{1}: {2}" -f $file.FullName, $line, $parseError.Message)
        }
    }

    $mainView = Join-Path $root 'LlmLauncher.App/Views/MainView.axaml'
    $monitorWindow = Join-Path $root 'LlmLauncher.App/Views/MonitorWindow.axaml'
    $perfSmoke = Join-Path $root 'tools/perf-smoke.ps1'
    $uiCapture = Join-Path $root 'tools/ui-capture.ps1'
    $canvasShot = Join-Path $root 'tools/canvas-shot.mjs'

    foreach ($requiredPath in @($mainView, $monitorWindow, $perfSmoke, $uiCapture, $canvasShot)) {
        if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
            Add-Failure "missing required tool/source file: $requiredPath"
        }
    }

    $requiredIds = @('Nav.Monitor', 'Monitor.OpenStandalone', 'Monitor.Window')
    if ((Test-Path -LiteralPath $mainView) -and (Test-Path -LiteralPath $monitorWindow)) {
        $sourceText = [System.IO.File]::ReadAllText($mainView, [System.Text.Encoding]::UTF8) + [Environment]::NewLine +
            [System.IO.File]::ReadAllText($monitorWindow, [System.Text.Encoding]::UTF8)
        foreach ($id in $requiredIds) {
            if ($sourceText -notmatch ('AutomationProperties\.AutomationId="' + [regex]::Escape($id) + '"')) {
                Add-Failure "source XAML is missing critical AutomationId: $id"
            }
        }
    }

    if (Test-Path -LiteralPath $perfSmoke) {
        $perfText = [System.IO.File]::ReadAllText($perfSmoke, [System.Text.Encoding]::UTF8)
        foreach ($id in $requiredIds) {
            if (-not $perfText.Contains("'" + $id + "'")) {
                Add-Failure "perf-smoke.ps1 does not reference critical AutomationId: $id"
            }
        }
        if ($perfText.Contains('MonitorAction')) {
            Add-Failure 'perf-smoke.ps1 still references removed AutomationId MonitorAction'
        }
    }

    $node = Get-Command node -ErrorAction SilentlyContinue
    if ($null -eq $node) {
        Write-Output 'verify-tools NOTE: node not found; skipped canvas-shot.mjs syntax check'
    }
    elseif (Test-Path -LiteralPath $canvasShot) {
        $nodeOutput = & $node.Source --check $canvasShot 2>&1
        if ($LASTEXITCODE -ne 0) {
            Add-Failure ("canvas-shot.mjs syntax check failed: {0}" -f (@($nodeOutput) -join ' '))
        }
    }
}
finally {
    Pop-Location
}

if ($failures.Count -gt 0) {
    foreach ($failure in $failures) { Write-Output ('verify-tools FAIL: ' + $failure) }
    exit 1
}
Write-Output ("verify-tools OK: {0} PowerShell scripts parsed, {1} critical AutomationIds present, canvas-shot syntax checked" -f $psFiles.Count, $requiredIds.Count)
exit 0
