#!/usr/bin/env bash
# Points scripts/package-windows.sh at a newer libmpv build, for when the pinned one has expired upstream
# (zhongfly/mpv-winbuild keeps about a month of daily builds; an expired pin fails CI and the Windows release with a 404).
# Usage: scripts/update-libmpv.sh [<release tag>]   (default: the newest release, e.g. 2026-12-15-412645e6e2)
# Downloads both archives (x64 and arm64), checks each holds libmpv-2.dll, and rewrites the five LIBMPV_* lines with
# the new names and SHA-256 sums. Commit the result. Needs: curl, 7z (or 7zz/7za). Uses GH_TOKEN if set (rate limit).
set -euo pipefail

REPO="zhongfly/mpv-winbuild"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TARGET="$ROOT/scripts/package-windows.sh"
SEVENZIP="$(command -v 7zz || command -v 7z || command -v 7za || true)"
[ -n "$SEVENZIP" ] || { echo "Needs 7-Zip (7zz, 7z or 7za) to check the archives" >&2; exit 1; }

tag="${1:-}"
if [ -n "$tag" ] && ! [[ "$tag" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}-[0-9a-f]+$ ]]; then
  echo "Not a release tag of $REPO: $tag (expected e.g. 2026-12-15-412645e6e2)" >&2
  exit 1
fi
api="https://api.github.com/repos/$REPO/releases/${tag:+tags/$tag}"
[ -n "$tag" ] || api="${api}latest"
auth=()
[ -z "${GH_TOKEN:-}" ] || auth=(-H "Authorization: Bearer $GH_TOKEN")
# The ${auth[@]+...} form: macOS's bash 3.2 takes an empty array for an unset variable.
release="$(curl -fsSL --retry 3 ${auth[@]+"${auth[@]}"} -H "Accept: application/vnd.github+json" "$api")"

# The asset URLs carry the tag and file name: .../releases/download/<tag>/mpv-dev-lgpl-<arch>-<date>-git-<hash>.7z
# (the x86_64-v3 build needs AVX2, so it isn't the one bundled).
url_for() {
  grep -oE "\"browser_download_url\": *\"[^\"]+/mpv-dev-lgpl-$1-[0-9]{8}-git-[0-9a-f]+\.7z\"" <<<"$release" \
    | head -n1 | sed -E 's/.*"(https[^"]+)"$/\1/'
}
x64_url="$(url_for x86_64)"
arm64_url="$(url_for aarch64)"
[ -n "$x64_url" ] && [ -n "$arm64_url" ] || { echo "No mpv-dev-lgpl x86_64/aarch64 archives in ${tag:-the newest release}" >&2; exit 1; }
base_url="${x64_url%/*}"
[ "${arm64_url%/*}" = "$base_url" ] || { echo "The two archives come from different releases" >&2; exit 1; }

current="$(sed -n 's|^LIBMPV_BASE_URL="${LIBMPV_BASE_URL:-\(.*\)}"$|\1|p' "$TARGET")"
[ -n "$current" ] || { echo "Couldn't find LIBMPV_BASE_URL in $TARGET" >&2; exit 1; }
if [ "$current" = "$base_url" ]; then
  echo "Already pinned to ${base_url##*/}"
  exit 0
fi

sha256() {
  if command -v sha256sum >/dev/null; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi
}

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
# check <url>: downloads the archive, makes sure libmpv-2.dll is in it, prints its SHA-256.
check() {
  local file="$work/${1##*/}"
  curl -fsSL --retry 3 -o "$file" "$1"
  "$SEVENZIP" l -ba "$file" libmpv-2.dll | grep -q "libmpv-2.dll" \
    || { echo "${1##*/} has no libmpv-2.dll" >&2; exit 1; }
  sha256 "$file"
}
x64_sha="$(check "$x64_url")"
arm64_sha="$(check "$arm64_url")"

# Rewritten into a copy first, so a failed edit leaves the script as it was.
sed -E \
  -e "s|^LIBMPV_BASE_URL=.*|LIBMPV_BASE_URL=\"\${LIBMPV_BASE_URL:-$base_url}\"|" \
  -e "s|^LIBMPV_X64=.*|LIBMPV_X64=\"${x64_url##*/}\"|" \
  -e "s|^LIBMPV_X64_SHA256=.*|LIBMPV_X64_SHA256=\"$x64_sha\"|" \
  -e "s|^LIBMPV_ARM64=.*|LIBMPV_ARM64=\"${arm64_url##*/}\"|" \
  -e "s|^LIBMPV_ARM64_SHA256=.*|LIBMPV_ARM64_SHA256=\"$arm64_sha\"|" \
  "$TARGET" >"$work/package-windows.sh"
[ "$(grep -cF -e "$x64_sha" -e "$arm64_sha" -e "$base_url" "$work/package-windows.sh")" = 3 ] \
  || { echo "Couldn't rewrite the LIBMPV_* lines in $TARGET" >&2; exit 1; }
cat "$work/package-windows.sh" >"$TARGET"

echo "libmpv: ${current##*/} -> ${base_url##*/}"
echo "  ${x64_url##*/}  $x64_sha"
echo "  ${arm64_url##*/}  $arm64_sha"
