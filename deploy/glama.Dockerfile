# Glama.ai sandboxed inspection Dockerfile for Haspra (.NET 10 MCP Server)
# Builds the embedded Svelte 5 Admin UI + Haspra.Host and executes `haspra --stdio`
# under a dedicated non-root user with zero open TCP ports.

FROM node:22-bookworm-slim AS ui-build
WORKDIR /src/admin-ui
COPY admin-ui/package.json admin-ui/package-lock.json ./
RUN npm ci
COPY admin-ui/ ./
RUN npm run check && npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS dotnet-build
WORKDIR /src
COPY Haspra.slnx Directory.Build.props ./
COPY src/ src/
COPY assets/ assets/
COPY docs/skills/ docs/skills/
COPY --from=ui-build /src/src/Haspra.Host/wwwroot src/Haspra.Host/wwwroot
RUN dotnet publish src/Haspra.Host/Haspra.Host.csproj -c Release -o /app/publish /p:UseAppHost=false /p:EnableSourceControlManagerQueries=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
LABEL org.opencontainers.image.source="https://github.com/kevinap29/haspra" \
      org.opencontainers.image.description="Haspra — Local-First .NET 10 Workspace MCP Daemon with 5-Gate Security, Diff Approval, Built-In SDLC Pack & --stdio/HTTP Transport" \
      org.opencontainers.image.licenses="Apache-2.0" \
      io.modelcontextprotocol.server.name="io.github.kevinap29/haspra"
RUN apt-get update \
    && apt-get install -y --no-install-recommends git \
    && apt-get clean \
    && rm -rf /var/lib/apt/lists/* \
    && git config --system safe.directory '*' \
    && groupadd --gid 10001 haspra \
    && useradd --uid 10001 --gid 10001 --create-home --shell /usr/sbin/nologin haspra \
    && mkdir -p /home/haspra/.config/haspra /home/haspra/.cache/haspra \
    && chown -R 10001:10001 /home/haspra
WORKDIR /app
COPY --from=dotnet-build /app/publish ./
USER haspra
ENV HOME=/home/haspra \
    HASPRA_DATA_DIR=/home/haspra/.config/haspra \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_EnableDiagnostics=0

ENTRYPOINT ["dotnet", "/app/haspra.dll", "--stdio"]
