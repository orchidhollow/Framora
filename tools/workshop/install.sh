#!/bin/bash
# Install the two compatible data revisions without modifying an existing checkout.
set -euo pipefail
case "$(uname -s)" in
  Darwin) default="$HOME/Library/Application Support/Framora" ;;
  *) default="${XDG_DATA_HOME:-$HOME/.local/share}/Framora" ;;
esac
base="${1:-$default}"
mkdir -p "$base"
staging="$(mktemp -d "$base/.workshop.XXXXXX")"
trap 'rm -rf "$staging"' EXIT

install_data() {
  local repo="$1" ref="$2" target="$base/$1" tmp="$staging/$1"
  if [[ -e "$target" || -L "$target" ]]; then
    echo "已有目录，原样保留 $target"
    return
  fi
  git init --quiet "$tmp"
  git -C "$tmp" remote add origin "https://github.com/hunmer/$repo.git"
  git -C "$tmp" config remote.origin.promisor true
  git -C "$tmp" config remote.origin.partialclonefilter blob:none
  git -C "$tmp" fetch --depth=1 --filter=blob:none origin "$ref"
  if [[ "$repo" == sprite-action-studio ]]; then
    git -C "$tmp" sparse-checkout set --no-cone '/presets/' '/resources/*/strips/' '/README.md' '/SKILL.md'
  fi
  git -C "$tmp" checkout --quiet --detach "$ref"
  mv "$tmp" "$target"
  echo "已安装 $target"
}
install_data sprite-action-studio 26e7cd64ba86a2e7cd699bcbd0f3a515e81946d3
install_data sprite-action-library 71ef3bd34745f6ec5256c4651fee54654363e3fb
