#!/usr/bin/env bash
# Prints the release notes: image digests, and the deploy files that disappeared since the previous release.
# Needs the full history and tags.
#   release-notes.sh <tag> <library-mcp digest> <library-ingest digest>
set -euo pipefail

tag="$1" mcp="$2" ingest="$3"
[[ "$mcp" == sha256:* && "$ingest" == sha256:* ]] || { echo "an image digest is missing" >&2; exit 1; }

# A final release is compared with the last final release, a candidate with whatever came before it.
exclude=()
[[ "$tag" == *-* ]] || exclude=(--exclude '*-*')
previous="$(git describe --tags --abbrev=0 --match 'v*' "${exclude[@]}" "$tag^" 2>/dev/null || true)"

cat <<NOTES
Unpack \`mcp-library-deploy-$tag.tar.gz\` into an empty folder, or over an existing installation to upgrade it: your \`.env\` is not in the archive and stays as it is. Then, in that folder:

\`\`\`
docker compose --profile ingest pull
docker compose up -d
\`\`\`

| Image | Digest |
|---|---|
| \`ghcr.io/mtomorowicz/library-mcp:$tag\` | \`$mcp\` |
| \`ghcr.io/mtomorowicz/library-ingest:$tag\` | \`$ingest\` |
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
