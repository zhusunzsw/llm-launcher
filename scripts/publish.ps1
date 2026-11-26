# 按固定 Profile 发布 LlmLauncher（folder / single）。
# 用法：pwsh -NoProfile -File scripts/publish.ps1 -Sku single
#       pwsh -NoProfile -File scripts/publish.ps1 -Sku folder -OutDir C:\Temp\llm-folder
# 必须走 PublishProfile：裸 `dotnet publish` 会把 libSkiaSharp.pdb（约 80 MB）和
# libHarfBuzzSharp.pdb（约 20 MB）带进输出，目录包会从约 118 MB 涨到约 141 MB。
# 两个 Profile 都在 LlmLauncher.App/Properties/PublishProfiles/ 下，PDB 已在 Profile 里排除。
param(
    [ValidateSet('folder', 'single')]
    [string]$Sku = 'single',

    [string]$OutDir
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $env:TEMP "llm-launcher-publish\$Sku"
}

$root = Split-Path -Parent $PSScriptRoot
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
