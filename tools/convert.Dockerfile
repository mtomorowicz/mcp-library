# Conversion base image: pandoc for EPUB, marker for PDF, pdftotext for the identity probe.
# Library.Ingest/Dockerfile layers the .NET runtime and the CLI on top of this image.
#
# marker 2.x runs its layout and OCR models through onnxruntime (the indra-ocr package) and never imports torch;
# its Surya VLM path needs a vllm server this image does not carry, so marker falls back to indra anyway.
# The pytorch/CUDA base image this used to build on added 8 GB that nothing loaded. TORCH_DEVICE=cpu makes marker
# pick its "fast" mode up front instead of trying to spawn the VLM server on every page that would want it.
FROM python:3.11.18-slim-bookworm

# Published as ghcr.io/mtomorowicz/library-convert by .github/workflows/convert-base.yml, on a convert-base-v* tag only.
ARG PANDOC_VERSION=3.14
ARG PANDOC_SHA256=dedb81f20345b76d7168ba551d90abceb707977fece789a79874094fe3833915
# Exact, because the README and the release name this version. When Debian replaces it the build fails: raise it here
# and in the README.
ARG POPPLER_VERSION=22.12.0-2+deb12u3
# Recorded in the manifests; the install below takes the version from convert.requirements.txt and checks that they agree.
ARG MARKER_VERSION=2.2.1

# libgssapi-krb5-2 is for the .NET runtime layered on top (Npgsql loads it).
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl ca-certificates "poppler-utils=${POPPLER_VERSION}" "libpoppler126=${POPPLER_VERSION}" libgssapi-krb5-2 \
 && curl -fsSL -o /tmp/pandoc.deb "https://github.com/jgm/pandoc/releases/download/${PANDOC_VERSION}/pandoc-${PANDOC_VERSION}-1-amd64.deb" \
 && echo "${PANDOC_SHA256}  /tmp/pandoc.deb" | sha256sum -c - \
 && dpkg -i /tmp/pandoc.deb \
 && rm -f /tmp/pandoc.deb \
 && rm -rf /var/lib/apt/lists/*

# marker leaves its OCR engine and most dependencies unpinned; the lock keeps a rebuild converting like the current shelf.
COPY convert.requirements.txt /tmp/convert.requirements.txt
RUN grep -q "^marker-pdf==${MARKER_VERSION} " /tmp/convert.requirements.txt \
 && pip install --no-cache-dir --require-hashes -r /tmp/convert.requirements.txt \
 && pip check \
 && rm -f /tmp/convert.requirements.txt

# Licence texts of the two GPL programs, and where their source is.
ARG CONVERT_BASE_TAG=local
RUN mkdir -p /licenses/pandoc /licenses/poppler \
 && cp /usr/share/doc/pandoc/copyright /usr/share/common-licenses/GPL-2 /licenses/pandoc/ \
 && cp /usr/share/doc/poppler-utils/copyright /usr/share/common-licenses/GPL-2 /usr/share/common-licenses/GPL-3 /licenses/poppler/ \
 && printf '%s\n' \
      "pandoc ${PANDOC_VERSION} (GPL-2.0-or-later) and Poppler ${POPPLER_VERSION} (GPL-2.0 or GPL-3.0)" \
      "Source: https://github.com/mtomorowicz/mcp-library/releases/tag/${CONVERT_BASE_TAG}" > /licenses/SOURCE

# marker_single with the OCR thread count from INDRA_THREADS; the ingest CLI calls this one.
COPY marker_single_threads /usr/local/bin/marker_single_threads
RUN chmod 755 /usr/local/bin/marker_single_threads

# marker downloads its layout and OCR models on first use; mount a volume here to keep them.
# Conversion__MarkerVersion is recorded in every PDF book manifest.
ENV TORCH_DEVICE=cpu \
    HF_HOME=/models/hf \
    Conversion__MarkerVersion=${MARKER_VERSION}

VOLUME ["/models"]
