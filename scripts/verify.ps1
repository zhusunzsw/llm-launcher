# 交付门禁：dotnet build + LlmLauncher --selftest + 版本/许可证检查，退出码即结果（0 = 通过）。
# 用法：pwsh -NoProfile -File scripts/verify.ps1
# 自动化跑不到的 App 层冒烟路径见 docs/plan/manual-check.md。
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    & dotnet build LlmLauncher.slnx --nologo
    if ($LASTEXITCODE -ne 0) { throw "构建失败，退出码 $LASTEXITCODE" }

    # 应用清单为 asInvoker；自检与版本统一走 dll，避免 WinExe 控制台附着差异。
    $dll = Join-Path $root 'LlmLauncher.App/bin/Debug/net10.0-windows/LlmLauncher.dll'
    if (-not (Test-Path -LiteralPath $dll)) { throw "找不到 $dll" }
    & dotnet $dll --selftest
    if ($LASTEXITCODE -ne 0) { throw "自检失败，退出码 $LASTEXITCODE" }

    $propsPath = Join-Path $root 'Directory.Build.props'
    $version = ([regex]::Match((Get-Content -LiteralPath $propsPath -Raw), '<Version>([^<]+)</Version>')).Groups[1].Value.Trim()
    if ([string]::IsNullOrWhiteSpace($version)) { throw 'Directory.Build.props 缺少 <Version>' }
    $versionOutput = (& dotnet $dll --version) -join "`n"
    if ($LASTEXITCODE -ne 0 -or $versionOutput -notmatch [regex]::Escape($version)) {
        throw "--version 输出与版本源不一致：$versionOutput"
    }

    $license = Join-Path $root 'LICENSE'
    if (-not (Test-Path -LiteralPath $license)) { throw '缺少 LICENSE' }
    if ((Get-Content -LiteralPath $license -Raw) -notmatch 'MITNC-1\.1') { throw 'LICENSE 不是 MITNC-1.1 文本' }

    # 文档防漂：reference 页不得手抄引擎表或参数清单，示例一律看导出快照。
    $docs = Get-ChildItem -LiteralPath (Join-Path $root 'docs/reference') -Filter '*.md'
    foreach ($doc in $docs) {
        $text = Get-Content -LiteralPath $doc.FullName -Raw
        if ($text -match '当前引擎表|照抄范例：现有引擎') {
            throw "文档防漂：$($doc.Name) 含手抄引擎表/参数清单，改为指向 %LOCALAPPDATA%\LlmLauncher\export\"
        }
    }

    Write-Host "verify OK: 构建 0 错误 0 警告，自检（含模板/导出快照一致性）、--version（$version）、LICENSE 与文档防漂全绿"
}
finally { Pop-Location }
