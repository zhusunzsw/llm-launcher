# 按固定 Profile 发布 LlmLauncher（folder / single）并产出 zip、校验文件。
# 用法：pwsh -NoProfile -File scripts/publish.ps1 -Sku single
#       pwsh -NoProfile -File scripts/publish.ps1 -Sku folder   # 默认输出到仓库 publish\folder
# 必须走 PublishProfile：裸 `dotnet publish` 会把 libSkiaSharp.pdb（约 80 MB）和
# libHarfBuzzSharp.pdb（约 20 MB）带进输出，目录包会从约 118 MB 涨到约 141 MB。
# 两个 Profile 都在 LlmLauncher.App/Properties/PublishProfiles/ 下，PDB 已在 Profile 里排除。
# zip 不附带 config.json.example：首次启动由程序内置默认模板自动生成配置（RR-03/RR-04 改判）。
# 门禁：默认先跑 scripts/verify.ps1；工作区有未提交改动时拒绝发布（本地冒烟可显式 -AllowDirty）；
# 版本必须来自当前 HEAD（ProductVersion 含提交短哈希）、LICENSE/README/发行说明必须存在。
param(
    [ValidateSet('folder', 'single')]
    [string]$Sku = 'single',

    [string]$OutDir,

    [switch]$AllowDirty,

    [switch]$SkipVerify
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $root "publish\$Sku"
}
$project = Join-Path $root 'LlmLauncher.App/LlmLauncher.App.csproj'
$profile = "win-x64-$Sku"
$profilePath = Join-Path $root "LlmLauncher.App/Properties/PublishProfiles/$profile.pubxml"
$license = Join-Path $root 'LICENSE'
$readme = Join-Path $root 'README.md'
$releaseNotes = Join-Path $root 'docs/release-notes.md'
$propsPath = Join-Path $root 'Directory.Build.props'

if (-not (Test-Path -LiteralPath $project)) { throw "找不到工程：$project" }
if (-not (Test-Path -LiteralPath $profilePath)) { throw "找不到发布 Profile：$profilePath" }
if (-not (Test-Path -LiteralPath $license)) { throw "缺少 LICENSE：$license" }
if (-not (Test-Path -LiteralPath $readme)) { throw "缺少 README：$readme" }
if (-not (Test-Path -LiteralPath $releaseNotes)) { throw "缺少发行说明：$releaseNotes" }
if (-not (Test-Path -LiteralPath $propsPath)) { throw "缺少版本源：$propsPath" }

$dirtyRaw = & git -C $root status --porcelain 2>$null
$dirtyExit = $LASTEXITCODE
if ($dirtyExit -ne 0) { throw '无法检查 git 工作区状态，拒绝发布不可追溯产物' }
$dirtyLines = @($dirtyRaw | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
if ($dirtyLines.Count -gt 0) {
    if (-not $AllowDirty) {
        $sample = ($dirtyLines | Select-Object -First 10) -join [Environment]::NewLine
        throw ("工作区有未提交改动（{0} 条），拒绝发布；请先提交，或仅在本地冒烟时显式加 -AllowDirty。{1}{2}" -f $dirtyLines.Count, [Environment]::NewLine, $sample)
    }
    Write-Warning ("工作区有未提交改动（{0} 条），因 -AllowDirty 继续发布；ProductVersion 的提交哈希不包含这些改动。" -f $dirtyLines.Count)
}

$version = ([regex]::Match((Get-Content -LiteralPath $propsPath -Raw), '<Version>([^<]+)</Version>')).Groups[1].Value.Trim()
if ([string]::IsNullOrWhiteSpace($version)) { throw 'Directory.Build.props 缺少 <Version>' }
$shaRaw = & git -C $root rev-parse --short HEAD 2>$null
$shaExit = $LASTEXITCODE
$sha = ($shaRaw | Select-Object -First 1)
if ($shaExit -ne 0 -or [string]::IsNullOrWhiteSpace($sha)) { throw '无法读取当前 git 提交，拒绝发布不可追溯产物' }
$sha = $sha.Trim()

if (-not $SkipVerify) {
    $verifyScript = Join-Path $PSScriptRoot 'verify.ps1'
    if (-not (Test-Path -LiteralPath $verifyScript)) { throw "找不到自动门禁脚本：$verifyScript" }
    & pwsh -NoProfile -File $verifyScript
    if ($LASTEXITCODE -ne 0) { throw "自动门禁 verify.ps1 失败（退出码 $LASTEXITCODE），拒绝发布" }
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

Write-Host "发布 $profile -> $OutDir（版本 $version+$sha）"
& dotnet publish $project -c Release -p:PublishProfile=$profile -o $OutDir
if ($LASTEXITCODE -ne 0) {
    Write-Host "dotnet publish 失败（退出码 $LASTEXITCODE）" -ForegroundColor Red
    exit $LASTEXITCODE
}

$exe = Join-Path $OutDir 'LlmLauncher.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "找不到发布可执行文件：$exe" }
$productVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
if ($productVersion -notlike "$version*" -or $productVersion -notlike "*$sha*") {
    throw "发布产物版本不可追溯：期望 ${version}+含 $sha，实际 $productVersion"
}

$files = @(Get-ChildItem -LiteralPath $OutDir -Recurse -File)
$bytes = ($files | Measure-Object -Property Length -Sum).Sum
if ($null -eq $bytes) { $bytes = 0 }
$mb = [math]::Round($bytes / 1MB, 2)
Write-Host ("发布完成：{0} 个文件，共 {1} MB，ProductVersion={2}" -f $files.Count, $mb, $productVersion)

$stage = Join-Path $root "publish\.stage-$Sku"
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
try {
    if ($Sku -eq 'single') {
        Copy-Item -LiteralPath $exe -Destination $stage
    } else {
        Get-ChildItem -LiteralPath $OutDir -Force |
            Where-Object { $_.Name -notin @('config.json', 'config.json.example', '.scratch', '.rsi', 'SHA256SUMS.txt') -and $_.Extension -ne '.pdb' } |
            Copy-Item -Destination $stage -Recurse -Force
    }
    Copy-Item -LiteralPath $readme -Destination $stage
    Copy-Item -LiteralPath $license -Destination $stage
    Copy-Item -LiteralPath $releaseNotes -Destination (Join-Path $stage 'RELEASE-NOTES.md')

    foreach ($forbidden in @('config.json', 'config.json.example')) {
        if (Test-Path -LiteralPath (Join-Path $stage $forbidden)) {
            throw "发行包不应包含 $forbidden"
        }
    }

    # 包内文件校验（不含校验清单自身）。
    $checksumLines = foreach ($f in Get-ChildItem -LiteralPath $stage -Recurse -File | Sort-Object FullName) {
        $rel = [IO.Path]::GetRelativePath($stage, $f.FullName) -replace '\\', '/'
        $hash = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $rel"
    }
    Set-Content -LiteralPath (Join-Path $stage 'SHA256SUMS.txt') -Value $checksumLines -Encoding utf8NoBOM

    $zipPath = Join-Path (Split-Path -Parent $OutDir) "LlmLauncher-$Sku.zip"
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zipPath -Force
    $zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $zipChecksum = Join-Path (Split-Path -Parent $OutDir) "SHA256SUMS-$Sku.txt"
    Set-Content -LiteralPath $zipChecksum -Value "$zipHash  $(Split-Path -Leaf $zipPath)" -Encoding utf8NoBOM
    Write-Host "打包完成：$zipPath"
    Write-Host "校验文件：$zipChecksum"
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
