#!/usr/bin/env bash
# 仅传入你自己由 Framora 导出的文件夹。Unity 会实际导入其中的动画包。
set -euo pipefail
if [[ $# -ne 1 || ! -d "$1" || ! -x "${UNITY_EDITOR:-}" ]]; then
  echo '设置 UNITY_EDITOR 为已安装的 Unity 可执行文件路径，传入一个导出目录。' >&2
  exit 2
fi
source_dir="$(cd "$(dirname "$0")" && pwd)"
export_dir="$(cd "$1" && pwd)"
package="$export_dir/Animation.unitypackage"
if [[ ! -f "$package" || ! -f "$export_dir/sprite.json" ]]; then
  echo '请同时勾选精灵图和 Unity 动画包。' >&2
  exit 2
fi
temp="$(mktemp -d "${TMPDIR:-/tmp}/framora-unity.XXXXXXXX")"
trap 'rm -rf "$temp"' EXIT
project="$temp/Project"
run_unity() {
  local logfile="$temp/$1.log"
  shift
  if ! "$UNITY_EDITOR" -batchmode -nographics -quit -logFile "$logfile" "$@"; then
    grep -E 'Exception|error CS|Aborting|FRAMORA_' "$logfile" | tail -n 16 >&2 || true
    exit 1
  fi
}
run_unity Create -createProject "$project"
mkdir -p "$project/Assets/Editor"
cp "$source_dir/FramoraClipSmoke.cs" "$project/Assets/Editor/"
cp "$export_dir/sprite.json" "$project/expected.json"
run_unity Import -projectPath "$project" -importPackage "$package"
run_unity Check -projectPath "$project" -executeMethod FramoraClipSmoke.Check
grep -F FRAMORA_OK "$temp/Check.log"
