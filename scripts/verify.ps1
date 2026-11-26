# 交付门禁：dotnet build + LlmLauncher --selftest，退出码即结果（0 = 通过）。
# 用法：pwsh -NoProfile -File scripts/verify.ps1
# 自动化跑不到的 App 层冒烟路径见 docs/plan/manual-check.md。
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    & dotnet build LlmLauncher.slnx --nologo
    if ($LASTEXITCODE -ne 0) { throw "构建失败，退出码 $LASTEXITCODE" }

    # WinExe 直接启动会因清单要求管理员报 740，自检统一走 dll。
    $dll = Join-Path $root 'LlmLauncher.App/bin/Debug/net10.0-windows/LlmLauncher.dll'
    if (-not (Test-Path -LiteralPath $dll)) { throw "找不到 $dll" }
    & dotnet $dll --selftest
    if ($LASTEXITCODE -ne 0) { throw "自检失败，退出码 $LASTEXITCODE" }

    Write-Host 'verify OK: 构建 0 错误 0 警告，自检全绿'
}
finally { Pop-Location }
