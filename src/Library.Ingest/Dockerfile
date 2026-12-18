# syntax=docker/dockerfile:1
# Ingest CLI: the .NET runtime and library-ingest on top of the conversion image (pandoc + marker + pdftotext).
# Build context is the repository root:  docker build -f src/Library.Ingest/Dockerfile .
# Published by the Conversion Base workflow; docker-compose.dev.yml passes a locally built one instead.
ARG CONVERT_IMAGE=ghcr.io/mtomorowicz/library-convert:v1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Library.Core/Library.Core.csproj src/Library.Core/packages.lock.json src/Library.Core/
COPY src/Library.Infrastructure/Library.Infrastructure.csproj src/Library.Infrastructure/packages.lock.json src/Library.Infrastructure/
COPY src/Library.Ingest/Library.Ingest.csproj src/Library.Ingest/packages.lock.json src/Library.Ingest/
RUN dotnet restore src/Library.Ingest --locked-mode
# The licence and notice files the packages carry; most of the licences ask for them to travel with the binaries.
RUN mkdir -p /licenses/nuget && cd /root/.nuget/packages \
 && find . -mindepth 3 -maxdepth 3 -type f \( -iname '*licen*' -o -iname '*notice*' \) -exec cp --parents -t /licenses/nuget {} +
COPY LICENSE THIRD-PARTY-NOTICES.md /licenses/
COPY src/ src/
# The release tag, with or without its v.
ARG VERSION=0.0.0-dev
RUN dotnet publish src/Library.Ingest -c Release --no-restore -o /app "-p:Version=${VERSION#v}"

FROM ${CONVERT_IMAGE}
ARG DOTNET_CHANNEL=10.0
# The conversion image is Debian slim; dotnet-install keeps us on the LTS channel's latest runtime patch.
RUN curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh \
 && bash /tmp/dotnet-install.sh --channel "${DOTNET_CHANNEL}" --runtime dotnet --install-dir /usr/share/dotnet \
 && ln -s /usr/share/dotnet/dotnet /usr/bin/dotnet \
 && rm -f /tmp/dotnet-install.sh
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_gcServer=0 \
    Conversion__PandocPath=/usr/bin/pandoc \
    Conversion__MarkerPath=/usr/local/bin/marker_single_threads
# marker_single as the ingest CLI calls it: with the figures of a PDF, and the OCR thread count from INDRA_THREADS.
COPY --chmod=755 tools/marker_single_threads tools/pdf_figures.py /usr/local/bin/
COPY --from=build /app /app
COPY --from=build /licenses /licenses
WORKDIR /data/library
ENTRYPOINT ["dotnet", "/app/library-ingest.dll"]
