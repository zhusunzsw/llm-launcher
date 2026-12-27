# 按固定 Profile 发布 LlmLauncher（folder / single）并产出 zip。
# 用法：pwsh -NoProfile -File scripts/publish.ps1 -Sku single
#       pwsh -NoProfile -File scripts/publish.ps1 -Sku folder   # 默认输出到仓库 publish\folder
# 必须走 PublishProfile：裸 `dotnet publish` 会把 libSkiaSharp.pdb（约 80 MB）和
# libHarfBuzzSharp.pdb（约 20 MB）带进输出，目录包会从约 118 MB 涨到约 141 MB。
# 两个 Profile 都在 LlmLauncher.App/Properties/PublishProfiles/ 下，PDB 已在 Profile 里排除。
# zip 不再附带 config.json.example：首次启动由程序内置默认模板自动生成配置（RR-03/RR-04 改判）。
param(
    [ValidateSet('folder', 'single')]
    [string]$Sku = 'single',

    [string]$OutDir
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $root "publish\$Sku"
}
$project = Join-Path $root 'LlmLauncher.App/LlmLauncher.App.csproj'
$profile = "win-x64-$Sku"
$profilePath = Join-Path $root "LlmLauncher.App/Properties/PublishProfiles/$profile.pubxml"

if (-not (Test-Path -LiteralPath $project)) { throw "找不到工程：$project" }
if (-not (Test-Path -LiteralPath $profilePath)) { throw "找不到发布 Profile：$profilePath" }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

Write-Host "发布 $profile -> $OutDir"
& dotnet publish $project -c Release -p:PublishProfile=$profile -o $OutDir
if ($LASTEXITCODE -ne 0) {
    Write-Host "dotnet publish 失败（退出码 $LASTEXITCODE）" -ForegroundColor Red
    exit $LASTEXITCODE
}

$files = @(Get-ChildItem -LiteralPath $OutDir -Recurse -File)
$bytes = ($files | Measure-Object -Property Length -Sum).Sum
if ($null -eq $bytes) { $bytes = 0 }
$mb = [math]::Round($bytes / 1MB, 2)
Write-Host ("发布完成：{0} 个文件，共 {1} MB" -f $files.Count, $mb)

# 两种 SKU 各产一个 zip；配置模板与真配置都不进包，README（及 LICENSE，若已存在）随包附带。
$stage = Join-Path $root "publish\.stage-$Sku"
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
try {
    $exe = Join-Path $OutDir 'LlmLauncher.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "找不到发布可执行文件：$exe" }
    if ($Sku -eq 'single') {
        Copy-Item -LiteralPath $exe -Destination $stage
    } else {
        Get-ChildItem -LiteralPath $OutDir -Force |
            Where-Object { $_.Name -notin @('config.json', 'config.json.example', '.scratch', '.rsi') -and $_.Extension -ne '.pdb' } |
            Copy-Item -Destination $stage -Recurse -Force
    }
    Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $stage
    $license = Join-Path $root 'LICENSE'
    if (Test-Path -LiteralPath $license) { Copy-Item -LiteralPath $license -Destination $stage }

    foreach ($forbidden in @('config.json', 'config.json.example')) {
        if (Test-Path -LiteralPath (Join-Path $stage $forbidden)) {
            throw "发行包不应包含 $forbidden"
        }
    }
    $zipPath = Join-Path (Split-Path -Parent $OutDir) "LlmLauncher-$Sku.zip"
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zipPath -Force
    Write-Host "打包完成：$zipPath"
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
