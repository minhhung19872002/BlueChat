# syntax=docker/dockerfile:1
# One image for every BlueChat .NET process. The process is chosen by the first argument:
#   docker run bluechat/server api|gateway|media
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY .editorconfig Directory.Build.props Directory.Packages.props BlueChat.slnx nuget.config ./
COPY src/ src/
# BlueID.AspNetCore comes from GitHub Packages (docs/00 D32): the read:packages token is a BuildKit secret, never a layer.
RUN --mount=type=secret,id=github_packages_token,env=GITHUB_PACKAGES_TOKEN \
    dotnet publish src/BlueChat.Api -c Release -o /out/api --nologo \
 && dotnet publish src/BlueChat.Gateway -c Release -o /out/gateway --nologo \
 && dotnet publish src/BlueChat.MediaNode -c Release -o /out/media --nologo \
 && dotnet publish src/BlueChat.Recorder -c Release -o /out/recorder --nologo

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
# libgssapi-krb5-2: loaded by Npgsql at start (GSS probing).
RUN apt-get update && apt-get install -y --no-install-recommends libgssapi-krb5-2 && rm -rf /var/lib/apt/lists/*
RUN groupadd -g 10001 bluechat && useradd -u 10001 -g bluechat -M -s /usr/sbin/nologin bluechat \
 && mkdir -p /var/log/bluechat /var/lib/bluechat-recorder && chown bluechat:bluechat /var/log/bluechat /var/lib/bluechat-recorder
COPY --from=build /out/ /app/
COPY deploy/docker/server-entrypoint.sh /usr/local/bin/bluechat
RUN chmod 0755 /usr/local/bin/bluechat
USER 10001:10001
ENV ASPNETCORE_HTTP_PORTS=8080 BC_LOG_DIR=/var/log/bluechat DOTNET_gcServer=1 DOTNET_EnableDiagnostics=0
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=3s --retries=5 CMD ["/usr/local/bin/bluechat", "healthcheck"]
ENTRYPOINT ["/usr/local/bin/bluechat"]
