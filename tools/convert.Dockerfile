# Conversion base image: pandoc for EPUB, marker for PDF, CUDA runtime for marker's models.
# Library.Ingest/Dockerfile layers the .NET runtime and the CLI on top of this image.
FROM pytorch/pytorch:2.9.1-cuda12.8-cudnn9-runtime

ARG PANDOC_VERSION=3.14
ARG MARKER_VERSION=2.2.1

RUN apt-get update \
 && apt-get install -y --no-install-recommends curl ca-certificates poppler-utils \
 && curl -fsSL -o /tmp/pandoc.deb "https://github.com/jgm/pandoc/releases/download/${PANDOC_VERSION}/pandoc-${PANDOC_VERSION}-1-amd64.deb" \
 && dpkg -i /tmp/pandoc.deb \
 && rm -f /tmp/pandoc.deb \
 && rm -rf /var/lib/apt/lists/*

RUN pip install --no-cache-dir "marker-pdf==${MARKER_VERSION}"

# marker downloads its layout and OCR models on first use; mount a volume here to keep them.
# Conversion__MarkerVersion is recorded in every PDF book manifest; the pinned pip version is the source of truth.
ENV TORCH_DEVICE=cuda \
    HF_HOME=/models/hf \
    Conversion__MarkerVersion=${MARKER_VERSION}

VOLUME ["/models"]
