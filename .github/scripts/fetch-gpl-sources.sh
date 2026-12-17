#!/usr/bin/env bash
# Downloads the source of the pandoc and Poppler versions inside a conversion base image.
#   fetch-gpl-sources.sh <image> <output folder>
set -euo pipefail

image="$1"
mkdir -p "$2"
out="$(cd "$2" && pwd)"

pandoc="$(docker run --rm "$image" pandoc --version | sed -n '1s/^pandoc //p')"
poppler="$(docker run --rm "$image" dpkg-query -W -f '${Version}' poppler-utils)"
[ -n "$pandoc" ] && [ -n "$poppler" ]

curl -fsSL --retry 3 -o "$out/pandoc-$pandoc-source.tar.gz" "https://github.com/jgm/pandoc/archive/refs/tags/$pandoc.tar.gz"

# apt checks the signatures, and fails when Debian no longer serves exactly this version.
docker run --rm "$image" sh -c '
  set -e
  sed -i "s/^Types: deb$/Types: deb deb-src/" /etc/apt/sources.list.d/debian.sources
  mkdir /src && cd /src && chmod 777 .
  { apt-get update && apt-get source --download-only "poppler='"$poppler"'"; } >&2
  tar -c *' > "$out/poppler-${poppler//+/-}-source.tar"

gzip -t "$out/pandoc-$pandoc-source.tar.gz"
for part in '\.dsc$' '\.orig\.tar\.' '\.debian\.tar\.'; do
  tar -tf "$out/poppler-${poppler//+/-}-source.tar" | grep "$part" > /dev/null
done
printf 'pandoc %s\nPoppler %s\n' "$pandoc" "$poppler" > "$out/VERSIONS"
