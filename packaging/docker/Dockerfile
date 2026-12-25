# DownloadMaster headless server (downloadmaster-cli serve) with yt-dlp and FFmpeg.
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
# A release tag such as 2026.12.01, or "latest".
ARG YTDLP_VERSION=latest
RUN set -eux; \
    apt-get update; \
    apt-get install -y --no-install-recommends ca-certificates curl ffmpeg; \
    case "$TARGETARCH" in \
      amd64) file=yt-dlp_linux ;; \
      arm64) file=yt-dlp_linux_aarch64 ;; \
      *) echo "unsupported architecture: $TARGETARCH" >&2; exit 1 ;; \
    esac; \
    if [ "$YTDLP_VERSION" = latest ]; then base=https://github.com/yt-dlp/yt-dlp/releases/latest/download; \
    else base="https://github.com/yt-dlp/yt-dlp/releases/download/$YTDLP_VERSION"; fi; \
    cd /tmp; \
    curl -fsSLO "$base/$file"; \
    curl -fsSLO "$base/SHA2-256SUMS"; \
    grep " $file\$" SHA2-256SUMS | sha256sum -c -; \
    install -m 755 "$file" /usr/local/bin/yt-dlp; \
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
