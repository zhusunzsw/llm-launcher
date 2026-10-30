#!/usr/bin/env bash
# 一次性运行器：跑 docs/README.md「防漂检查」R1/R3 + 引用有效性 + R7（git-bash 用；用户要求不进仓库，用完可删）
cd "$(dirname "$0")" || exit 9
echo "== R3 fence blocks >20 lines =="
awk '/^```/{if(f&&n>20)print FILENAME":L"NR" "n"行"; f=!f; n=0; next} f{n++}' docs/*.md docs/*/*.md
echo "== R1 bare line ranges =="
grep -rnE '[0-9]{3,4}\s*[–-]\s*[0-9]{3,4}' docs/ AGENTS.md | grep -v '❌'
echo "== check2: reference validity =="
grep -rhoE 'LlmLauncher/[^ `））、，]+\.cs:[A-Za-z_][A-Za-z0-9_]*' docs/ AGENTS.md | sort -u |
while IFS=: read -r p s; do
  [ -f "$p" ] || { echo "缺文件: $p"; continue; }
  grep -q "\b$s\b" "$p" || echo "缺符号: $p:$s"
done
echo "== R7 AGENTS.md lines =="
wc -l AGENTS.md
echo "== M1 grep: WinForms in service layer (expect 0) =="
grep -rln "System.Windows.Forms" LlmLauncher/3.功能实现/ | wc -l
echo DONE
