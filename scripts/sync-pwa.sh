#!/usr/bin/env bash
set -euo pipefail

SOURCE_BRANCH="${1:-main}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
cd "$REPO_ROOT"

if git rev-parse --verify "$SOURCE_BRANCH" >/dev/null 2>&1; then
  REF="$SOURCE_BRANCH"
elif git rev-parse --verify "origin/$SOURCE_BRANCH" >/dev/null 2>&1; then
  REF="origin/$SOURCE_BRANCH"
else
  echo "Branch '$SOURCE_BRANCH' or 'origin/$SOURCE_BRANCH' not found." >&2
  exit 1
fi

TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT

git archive "$REF" index.html manifest.webmanifest sw.js icon.svg icon-180.png icon-192.png icon-512.png vendor | tar -x -C "$TMP_DIR"

for DEST in "$REPO_ROOT/windows/wwwroot" "$REPO_ROOT/android/www"; do
  rm -rf "$DEST"
  mkdir -p "$DEST"
  cp -R "$TMP_DIR"/. "$DEST"/
  echo "Synced PWA assets from $REF -> $DEST"
done
