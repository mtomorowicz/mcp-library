# syntax=docker/dockerfile:1
# MCP server: Streamable HTTP on :8080 inside the container; compose maps it to 8321 on the LAN interface.
# Build context is the repository root:  docker build -f src/Library.Mcp/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Library.Core/Library.Core.csproj src/Library.Core/packages.lock.json src/Library.Core/
COPY src/Library.Infrastructure/Library.Infrastructure.csproj src/Library.Infrastructure/packages.lock.json src/Library.Infrastructure/
COPY src/Library.Mcp/Library.Mcp.csproj src/Library.Mcp/packages.lock.json src/Library.Mcp/
RUN dotnet restore src/Library.Mcp --locked-mode
# The licence and notice files the packages carry; most of the licences ask for them to travel with the binaries.
RUN mkdir -p /licenses/nuget && cd /root/.nuget/packages \
 && find . -mindepth 3 -maxdepth 3 -type f \( -iname '*licen*' -o -iname '*notice*' \) -exec cp --parents -t /licenses/nuget {} +
COPY LICENSE THIRD-PARTY-NOTICES.md /licenses/
COPY src/ src/
# The release tag, with or without its v.
ARG VERSION=0.0.0-dev
RUN dotnet publish src/Library.Mcp -c Release --no-restore -o /app "-p:Version=${VERSION#v}"

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    ASPNETCORE_HTTP_PORTS=8080 \
    Library__DataRoot=/data/library
WORKDIR /app
COPY --from=build /app .
COPY --from=build /licenses /licenses
# The aspnet image ships a non-root "app" user; the data volume is mounted read-only.
USER $APP_UID
EXPOSE 8080
# No curl in the aspnet image: bash opens the socket itself and checks the status line.
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
  CMD bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /healthz HTTP/1.0\r\nHost: localhost\r\n\r\n" >&3 && head -n 1 <&3 | grep -q " 200 "'
ENTRYPOINT ["dotnet", "Library.Mcp.dll"]
