# Conversion base image: pandoc for EPUB, marker for PDF, pdftotext for the identity probe.
# Library.Ingest/Dockerfile layers the .NET runtime and the CLI on top of this image.
#
# marker 2.x runs its layout and OCR models through onnxruntime (the indra-ocr package) and never imports torch;
# its Surya VLM path needs a vllm server this image does not carry, so marker falls back to indra anyway.
# The pytorch/CUDA base image this used to build on added 8 GB that nothing loaded. TORCH_DEVICE=cpu makes marker
# pick its "fast" mode up front instead of trying to spawn the VLM server on every page that would want it.
FROM python:3.11-slim-bookworm

ARG PANDOC_VERSION=3.14
ARG MARKER_VERSION=2.2.1
# marker does not pin its OCR engine; pinned here so a rebuild converts the same way as the shelf was built.
ARG INDRA_VERSION=1.2.0

# libgssapi-krb5-2 is for the .NET runtime layered on top (Npgsql loads it).
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl ca-certificates poppler-utils libgssapi-krb5-2 \
 && curl -fsSL -o /tmp/pandoc.deb "https://github.com/jgm/pandoc/releases/download/${PANDOC_VERSION}/pandoc-${PANDOC_VERSION}-1-amd64.deb" \
 && dpkg -i /tmp/pandoc.deb \
 && rm -f /tmp/pandoc.deb \
 && rm -rf /var/lib/apt/lists/*

RUN pip install --no-cache-dir "marker-pdf==${MARKER_VERSION}" "indra-ocr==${INDRA_VERSION}" \
 && pip check

# marker_single with the OCR thread count from INDRA_THREADS; the ingest CLI calls this one.
COPY marker_single_threads /usr/local/bin/marker_single_threads
RUN chmod 755 /usr/local/bin/marker_single_threads

# marker downloads its layout and OCR models on first use; mount a volume here to keep them.
# Conversion__MarkerVersion is recorded in every PDF book manifest; the pinned pip version is the source of truth.
ENV TORCH_DEVICE=cpu \
    HF_HOME=/models/hf \
    Conversion__MarkerVersion=${MARKER_VERSION}

VOLUME ["/models"]
