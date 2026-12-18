#!/usr/bin/env bash
# Prints the release notes: the version's section of CHANGELOG.md, how to install, image digests, and the deploy files
# that disappeared since the previous release.
# Needs the full history and tags.
#   release-notes.sh <tag> <library-mcp digest> <library-ingest digest> <library-web digest>
set -euo pipefail

tag="$1" mcp="$2" ingest="$3" web="$4"
[[ "$mcp" == sha256:* && "$ingest" == sha256:* && "$web" == sha256:* ]] || { echo "an image digest is missing" >&2; exit 1; }

# A final release is compared with the last final release, a candidate with whatever came before it.
exclude=()
[[ "$tag" == *-* ]] || exclude=(--exclude '*-*')
previous="$(git describe --tags --abbrev=0 --match 'v*' "${exclude[@]}" "$tag^" 2>/dev/null || true)"

repository=https://github.com/mtomorowicz/mcp-library

"$(dirname "$0")/changelog-section.sh" "$tag"

cat <<NOTES

## Install or upgrade

**New here?** Follow [Install]($repository/blob/$tag/README.md#install).

**Upgrading?** In the installation folder, back up, unpack the new archive over it and start again. Your \`.env\` is not in the archive and stays as it is.

\`\`\`
docker compose run --rm backup once
tar -xzf mcp-library-deploy-$tag.tar.gz -C .
docker compose --profile ingest pull
docker compose up -d
\`\`\`

## Images

| Image | Digest |
|---|---|
| \`ghcr.io/mtomorowicz/library-mcp:$tag\` | \`$mcp\` |
| \`ghcr.io/mtomorowicz/library-ingest:$tag\` | \`$ingest\` |
| \`ghcr.io/mtomorowicz/library-web:$tag\` | \`$web\` |
NOTES

[ -n "$previous" ] || exit 0
removed="$(comm -23 \
  <(git ls-tree -r --name-only "$previous:deploy" | grep -v '^docker-compose\.dev\.yml$' | LC_ALL=C sort) \
  <(git ls-tree -r --name-only "$tag:deploy" | LC_ALL=C sort))"
if [ -n "$removed" ]; then
  printf '\nRemoved since %s; delete these from the installation folder:\n\n' "$previous"
  sed 's/.*/- `&`/' <<< "$removed"
else
  printf '\nNo files were removed since %s.\n' "$previous"
fi
printf '\n[All changes since %s](%s/compare/%s...%s)\n' "$previous" "$repository" "$previous" "$tag"
