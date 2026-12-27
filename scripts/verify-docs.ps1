# 文档校验（纯 PowerShell 7，零外部依赖）：R7/R3/R5/R1、源码引用、Markdown 本地链接与 README 索引覆盖。
# 用法：pwsh -NoProfile -File scripts/verify-docs.ps1 [-Root <repo-root>]
param([string]$Root = (Split-Path -Parent $PSScriptRoot))

$ErrorActionPreference = 'Stop'
$script:failures = [System.Collections.Generic.List[string]]::new()
$script:sourceCache = @{}
$script:rootFull = ''
$pushed = $false

function Add-Failure([string]$File, [string]$Detail) {
    [void]$script:failures.Add(('{0}:{1}' -f $File, $Detail))
}

function Get-RelPath([string]$FullName) {
    return [System.IO.Path]::GetRelativePath($script:rootFull, $FullName).Replace('\', '/')
}

function Get-FenceInfo {
    param($Lines)
    $inside = [bool[]]::new($Lines.Count)
    $blocks = [System.Collections.Generic.List[object]]::new()
    $inFence = $false
    $start = 0
    $count = 0
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        if ($Lines[$i] -match '^\x60{3}') {
            $inside[$i] = $true
            if (-not $inFence) {
                $inFence = $true
                $start = $i + 1
                $count = 0
            }
            else {
                $blocks.Add([pscustomobject]@{ StartLine = $start; Count = $count; Closed = $true })
                $inFence = $false
            }
        }
        elseif ($inFence) {
            $inside[$i] = $true
            $count++
        }
    }
    if ($inFence) {
        $blocks.Add([pscustomobject]@{ StartLine = $start; Count = $count; Closed = $false })
    }
    return [pscustomobject]@{ Inside = $inside; Blocks = $blocks }
}

function Get-MarkdownLinkTargets {
    param($Lines, $FenceMask)
    $result = [System.Collections.Generic.List[object]]::new()
    $linkRe = [regex]'\[[^\]]*\]\(([^)]*)\)'
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        if ($FenceMask -and $FenceMask[$i]) { continue }
        foreach ($m in $linkRe.Matches($Lines[$i])) {
            $raw = $m.Groups[1].Value.Trim()
            if ([string]::IsNullOrWhiteSpace($raw)) { continue }
            if ($raw.StartsWith('<')) {
                $end = $raw.IndexOf('>')
                if ($end -lt 1) { continue }
                $target = $raw.Substring(1, $end - 1).Trim()
            }
            else {
                $target = ($raw -split '\s+', 2)[0]
            }
            if ([string]::IsNullOrWhiteSpace($target)) { continue }
            if ($target -match '^(?i:https?://|mailto:|#)') { continue }
            $hash = $target.IndexOf('#')
            if ($hash -ge 0) { $target = $target.Substring(0, $hash) }
            if ([string]::IsNullOrWhiteSpace($target)) { continue }
            $result.Add([pscustomobject]@{ Target = $target; Line = $i + 1 })
        }
    }
    return $result
}

function Test-LocalLinks {
    param([string]$FullName, [string]$RelPath, $Links)
    $baseDir = Split-Path -Parent $FullName
    foreach ($lnk in @($Links)) {
        try {
            if ([System.IO.Path]::IsPathRooted($lnk.Target)) {
                $candidate = [System.IO.Path]::GetFullPath($lnk.Target)
            }
            else {
                $candidate = [System.IO.Path]::GetFullPath((Join-Path $baseDir $lnk.Target))
            }
        }
        catch {
            Add-Failure $RelPath ('invalid local link at line {0}: {1}' -f $lnk.Line, $lnk.Target)
            continue
        }
        if (-not (Test-Path -LiteralPath $candidate)) {
            Add-Failure $RelPath ('local link target not found at line {0}: {1}' -f $lnk.Line, $lnk.Target)
        }
    }
}

try {
    if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
        Add-Failure $Root 'root directory not found'
    }
    else {
        $script:rootFull = (Resolve-Path -LiteralPath $Root).ProviderPath
        Push-Location -LiteralPath $script:rootFull
        $pushed = $true

        # R7：AGENTS.md 行数 <= 100。
        $agentsPath = Join-Path $script:rootFull 'AGENTS.md'
        $agentsLines = $null
        $agentsLineCount = 0
        if (-not (Test-Path -LiteralPath $agentsPath -PathType Leaf)) {
            Add-Failure 'AGENTS.md' 'file not found'
        }
        else {
            $agentsLines = @([System.IO.File]::ReadAllLines($agentsPath, [System.Text.Encoding]::UTF8))
            $agentsLineCount = $agentsLines.Count
            if ($agentsLineCount -gt 100) {
                Add-Failure 'AGENTS.md' ('R7 has {0} lines (max 100)' -f $agentsLineCount)
            }
        }

        $docsRoot = Join-Path $script:rootFull 'docs'
        $docFiles = @()
        if (-not (Test-Path -LiteralPath $docsRoot -PathType Container)) {
            Add-Failure 'docs' 'directory not found'
        }
        else {
            $docFiles = @(Get-ChildItem -LiteralPath $docsRoot -Recurse -File -Filter '*.md' | Sort-Object FullName)
        }

        $lineRefPattern = 'LlmLauncher\.(?:Core|App)/[^\s\x60<>()\[\]{}，。；：、（）【】「」《》]+?\.(?:cs|axaml):\d+(?:\s*[-–—~]\s*\d+)?(?![0-9A-Za-z_])'
        $symbolRefPattern = '(?<path>LlmLauncher\.(?:Core|App)/[^\s\x60<>()\[\]{}，。；：、（）【】「」《》]+?\.(?:cs|axaml)):(?<symbol>[A-Za-z_][A-Za-z0-9_]*)'

        foreach ($doc in $docFiles) {
            $rel = Get-RelPath $doc.FullName
            $lines = @([System.IO.File]::ReadAllLines($doc.FullName, [System.Text.Encoding]::UTF8))
            $fence = Get-FenceInfo $lines

            # R3：围栏代码块内部行数 <= 20。
            foreach ($b in $fence.Blocks) {
                if (-not $b.Closed) {
                    Add-Failure $rel ('R3 unclosed fenced block starting at line {0} ({1} lines)' -f $b.StartLine, $b.Count)
                }
                elseif ($b.Count -gt 20) {
                    Add-Failure $rel ('R3 fenced block starting at line {0} has {1} lines (max 20)' -f $b.StartLine, $b.Count)
                }
            }

            # R5：三行元数据；非无源码页的校对必须带 7 位小写十六进制 commit。
            $reader = $null
            $coverage = $null
            $proof = $null
            for ($i = 0; $i -lt $lines.Count; $i++) {
                if ($fence.Inside[$i]) { continue }
                $textLine = $lines[$i]
                if ($null -eq $reader -and $textLine -match '^> 读者：(.*)$') { $reader = $Matches[1].Trim() }
                if ($null -eq $coverage -and $textLine -match '^> 覆盖源码：(.*)$') { $coverage = $Matches[1].Trim() }
                if ($null -eq $proof -and $textLine -match '^> 校对：(.*)$') { $proof = $Matches[1].Trim() }
            }

            $isSourcePage = $false
            if (-not [string]::IsNullOrWhiteSpace($coverage)) {
                $isSourcePage = -not $coverage.StartsWith('（无对应源码', [System.StringComparison]::Ordinal)
            }
            if ($rel -ne 'docs/release-notes.md') {
                if ([string]::IsNullOrWhiteSpace($reader)) { Add-Failure $rel "R5 missing or empty '> 读者：' metadata line" }
                if ([string]::IsNullOrWhiteSpace($coverage)) { Add-Failure $rel "R5 missing or empty '> 覆盖源码：' metadata line" }
                if ([string]::IsNullOrWhiteSpace($proof)) { Add-Failure $rel "R5 missing or empty '> 校对：' metadata line" }
                elseif ($isSourcePage -and $proof -cnotmatch '^[0-9a-f]{7}(?![0-9A-Fa-f])') {
                    Add-Failure $rel ("R5 校对 must start with a 7-char lowercase hex commit (got '{0}')" -f $proof)
                }
            }

            # R1 与引用有效性：仅源码页；docs/README.md 的规则示例始终豁免。
            if ($isSourcePage -and $rel -ne 'docs/README.md') {
                for ($i = 0; $i -lt $lines.Count; $i++) {
                    $scanLine = $lines[$i]
                    if (-not $scanLine.Contains('❌')) {
                        foreach ($m in [regex]::Matches($scanLine, $lineRefPattern)) {
                            Add-Failure $rel ('R1 line-number reference at line {0}: {1}' -f ($i + 1), $m.Value)
                        }
                    }
                    foreach ($m in [regex]::Matches($scanLine, $symbolRefPattern)) {
                        $refPath = $m.Groups['path'].Value
                        $symbol = $m.Groups['symbol'].Value
                        try { $sourceFull = [System.IO.Path]::GetFullPath((Join-Path $script:rootFull $refPath)) }
                        catch { Add-Failure $rel ('invalid source reference path at line {0}: {1}:{2}' -f ($i + 1), $refPath, $symbol); continue }
                        if (-not (Test-Path -LiteralPath $sourceFull -PathType Leaf)) {
                            Add-Failure $rel ('source reference file not found at line {0}: {1}:{2}' -f ($i + 1), $refPath, $symbol)
                            continue
                        }
                        if (-not $script:sourceCache.ContainsKey($sourceFull)) {
                            try { $script:sourceCache[$sourceFull] = [System.IO.File]::ReadAllText($sourceFull, [System.Text.Encoding]::UTF8) }
                            catch { $script:sourceCache[$sourceFull] = $null }
                        }
                        $sourceText = $script:sourceCache[$sourceFull]
                        if ($null -eq $sourceText) {
                            Add-Failure $rel ('source reference file unreadable at line {0}: {1}' -f ($i + 1), $refPath)
                            continue
                        }
                        $symbolRe = '(?<![A-Za-z0-9_])' + [regex]::Escape($symbol) + '(?![A-Za-z0-9_])'
                        if (-not [regex]::IsMatch($sourceText, $symbolRe)) {
                            Add-Failure $rel ('source symbol not found at line {0}: {1}:{2}' -f ($i + 1), $refPath, $symbol)
                        }
                    }
                }
            }

            $links = @(Get-MarkdownLinkTargets -Lines $lines -FenceMask $fence.Inside)
            Test-LocalLinks -FullName $doc.FullName -RelPath $rel -Links $links
        }

        # R4 的一个可机械检查切口：reference 页不手抄引擎表或参数清单。
        $referenceRoot = Join-Path $script:rootFull 'docs/reference'
        if (Test-Path -LiteralPath $referenceRoot -PathType Container) {
            Get-ChildItem -LiteralPath $referenceRoot -Filter '*.md' -File | ForEach-Object {
                $text = [System.IO.File]::ReadAllText($_.FullName, [System.Text.Encoding]::UTF8)
                if ($text -match '当前引擎表|照抄范例：现有引擎') {
                    Add-Failure (Get-RelPath $_.FullName) 'reference 页不得手抄引擎表/参数清单，改为指向导出快照'
                }
            }
        }

        if ($null -ne $agentsLines) {
            $agentsFence = Get-FenceInfo $agentsLines
            $agentsLinks = @(Get-MarkdownLinkTargets -Lines $agentsLines -FenceMask $agentsFence.Inside)
            Test-LocalLinks -FullName $agentsPath -RelPath 'AGENTS.md' -Links $agentsLinks
        }

        # 索引覆盖：docs/README.md 的所有本地 Markdown 链接解析并规范化后，须覆盖 docs 下全部 .md（自身除外）。
        $readmeFull = Join-Path $docsRoot 'README.md'
        if (-not (Test-Path -LiteralPath $readmeFull -PathType Leaf)) {
            Add-Failure 'docs/README.md' 'index file not found'
        }
        else {
            $readmeLines = @([System.IO.File]::ReadAllLines($readmeFull, [System.Text.Encoding]::UTF8))
            $readmeFence = Get-FenceInfo $readmeLines
            $readmeLinks = @(Get-MarkdownLinkTargets -Lines $readmeLines -FenceMask $readmeFence.Inside)
            $linked = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
            foreach ($lnk in $readmeLinks) {
                try { $targetFull = [System.IO.Path]::GetFullPath((Join-Path $docsRoot $lnk.Target)) }
                catch { continue }
                [void]$linked.Add($targetFull.Replace('\', '/').ToLowerInvariant())
            }
            foreach ($d in $docFiles) {
                if ($d.FullName -ieq $readmeFull) { continue }
                $norm = [System.IO.Path]::GetFullPath($d.FullName).Replace('\', '/').ToLowerInvariant()
                if (-not $linked.Contains($norm)) {
                    Add-Failure 'docs/README.md' ('index missing {0}' -f (Get-RelPath $d.FullName))
                }
            }
        }
    }
}
catch {
    Add-Failure '.' ('unexpected error: ' + $_.Exception.Message)
}
finally {
    if ($pushed) { Pop-Location }
}

if ($script:failures.Count -gt 0) {
    foreach ($failure in $script:failures) { Write-Output ('verify-docs FAIL: ' + $failure) }
    exit 1
}
Write-Output ('verify-docs OK: {0} docs, AGENTS.md {1} lines, all checks passed' -f $docFiles.Count, $agentsLineCount)
exit 0
