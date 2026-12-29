# 交付门禁：dotnet build（0 错误 0 警告）+ verify-docs + verify-tools + LlmLauncher --selftest + 版本/许可证检查，退出码即结果（0 = 通过）。
# 用法：pwsh -NoProfile -File scripts/verify.ps1
# 自动化跑不到的 App 层冒烟路径见 docs/plan/manual-check.md；CI 只执行自动门禁，手工发版清单由发版人负责。
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    # 捕获构建输出并原样打印；独立扫描 warning 诊断，不依赖 csproj 的 TreatWarningsAsErrors 是否漂移。
    $buildOutput = @(& dotnet build LlmLauncher.slnx --nologo 2>&1)
    $buildExit = $LASTEXITCODE
    foreach ($line in $buildOutput) { Write-Host $line }
    if ($buildExit -ne 0) { throw "构建失败，退出码 $buildExit" }
    $warningLines = @($buildOutput | ForEach-Object { $_.ToString() } | Where-Object { $_ -match '(: warning [A-Z]+\d+|: warning )' })
    if ($warningLines.Count -gt 0) {
        throw "构建输出含 warning 诊断（csproj 警告即错误可能已漂移）：`n$($warningLines -join "`n")"
    }

    # 文档结构/链接/源码符号校验（由独立脚本拥有；非零退出即失败）。
    $verifyDocs = Join-Path $PSScriptRoot 'verify-docs.ps1'
    if (-not (Test-Path -LiteralPath $verifyDocs)) { throw "找不到 $verifyDocs" }
    & $verifyDocs
    if ($LASTEXITCODE -ne 0) { throw "文档校验失败，退出码 $LASTEXITCODE" }

    # 工具静态门禁：PowerShell 语法、关键 AutomationId 与脚本引用、canvas-shot 语法。
    $verifyTools = Join-Path $PSScriptRoot 'verify-tools.ps1'
    if (-not (Test-Path -LiteralPath $verifyTools)) { throw "找不到 $verifyTools" }
    & $verifyTools
    if ($LASTEXITCODE -ne 0) { throw "工具静态校验失败，退出码 $LASTEXITCODE" }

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

    Write-Host "verify OK: 构建 0 错误 0 警告；自检通过（含内置模板=仓库 config.json.example、模板字段⊆强类型 schema、模板无本机路径/密钥、隔离临时目录导出快照往返与篡改检出）；--version（$version）、LICENSE、文档校验与工具静态校验全绿"
}
finally { Pop-Location }
