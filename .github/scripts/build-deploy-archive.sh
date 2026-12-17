#!/usr/bin/env bash
# Builds mcp-library-deploy-<version>.tar.gz and SHA256SUMS from the committed deploy/ folder.
#   build-deploy-archive.sh <version> <output folder>
set -euo pipefail

version="$1"
out="$(mkdir -p "$2" && cd "$2" && pwd)"
[[ "$version" =~ ^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$ ]] || { echo "not a usable image tag: $version" >&2; exit 1; }
cd "$(dirname "$0")/../.."

stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT

# From the commit, not the working tree: an untracked .env can never get in.
# Git for Windows would otherwise write CRLF, which breaks backup.sh in its Linux container.
git -c core.autocrlf=false -c core.eol=lf archive HEAD:deploy | tar -x -C "$stage"
rm "$stage/docker-compose.dev.yml"

# A release host has no LIBRARY_VERSION: the files name the images they were released with.
sed -i "s|\${LIBRARY_VERSION:?set LIBRARY_VERSION}|$version|g" "$stage"/docker-compose*.yml
if grep -n '\${LIBRARY_VERSION' "$stage"/docker-compose*.yml; then
  echo "LIBRARY_VERSION is still a variable in the lines above" >&2
  exit 1
fi

name="mcp-library-deploy-$version.tar.gz"
tar --sort=name --owner=0 --group=0 --numeric-owner --mtime="@$(git log -1 --format=%ct)" \
  -C "$stage" -cf - $(ls -A "$stage") | gzip -n > "$out/$name"
(cd "$out" && sha256sum --text "$name" > SHA256SUMS)
echo "$out/$name"
