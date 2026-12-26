# DownloadMaster headless server (downloadmaster-cli serve) with yt-dlp, Deno (for YouTube) and FFmpeg.
# Build from the repo root:  docker build -f packaging/docker/Dockerfile -t downloadmaster .
# Usage: see "Docker" in README.md.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /repo
COPY Directory.Build.props ./
COPY src/ src/
RUN dotnet publish src/DownloadMaster.Cli/DownloadMaster.Cli.csproj -c Release -a "$TARGETARCH" --self-contained false -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0
ARG TARGETARCH
# A release tag such as 2026.12.01 (stays at it), or "latest" (updates itself in /data).
ARG YTDLP_VERSION=latest
RUN set -eux; \
    apt-get update; \
    apt-get install -y --no-install-recommends ca-certificates curl ffmpeg unzip; \
    case "$TARGETARCH" in \
      amd64) file=yt-dlp_linux; deno=deno-x86_64-unknown-linux-gnu ;; \
      arm64) file=yt-dlp_linux_aarch64; deno=deno-aarch64-unknown-linux-gnu ;; \
      *) echo "unsupported architecture: $TARGETARCH" >&2; exit 1 ;; \
    esac; \
    version="$YTDLP_VERSION"; \
    if [ "$version" = latest ]; then \
      version="$(curl -fsSL -o /dev/null -w '%{url_effective}' https://github.com/yt-dlp/yt-dlp/releases/latest)"; version="${version##*/}"; fi; \
    base="https://github.com/yt-dlp/yt-dlp/releases/download/$version"; \
    cd /tmp; \
    curl -fsSLO "$base/$file"; \
    curl -fsSLO "$base/SHA2-256SUMS"; \
    grep " $file\$" SHA2-256SUMS | sha256sum -c -; \
    install -m 755 "$file" /usr/local/bin/yt-dlp; \
    if [ "$YTDLP_VERSION" = latest ]; then echo "$version" > /usr/local/bin/yt-dlp.version; fi; \
    curl -fsSLO "https://github.com/denoland/deno/releases/latest/download/$deno.zip"; \
    curl -fsSL "https://github.com/denoland/deno/releases/latest/download/$deno.zip.sha256sum" | sha256sum -c -; \
    unzip -q "$deno.zip" deno -d /usr/local/bin; \
    chmod 755 /usr/local/bin/deno; \
    apt-get purge -y --auto-remove unzip; \
    rm -rf /tmp/* /var/lib/apt/lists/*

COPY --from=build /app /app
RUN ln -s /app/downloadmaster-cli /usr/local/bin/downloadmaster-cli \
    && mkdir -p /data /downloads && chown "$APP_UID" /data /downloads
# Settings, pairing token, certificate and the download list.
ENV DOWNLOADMASTER_DATA_DIR=/data
VOLUME ["/data", "/downloads"]
EXPOSE 45781
USER $APP_UID
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s CMD ["downloadmaster-cli", "status"]
ENTRYPOINT ["downloadmaster-cli"]
CMD ["serve", "--network", "-o", "/downloads"]
