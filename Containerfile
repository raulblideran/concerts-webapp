# syntax=docker/dockerfile:1

# ---- dev: SDK + tools, source is bind-mounted at /src by dev.sh ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS dev

RUN apt-get update \
    && apt-get install -y --no-install-recommends sqlite3 \
    && rm -rf /var/lib/apt/lists/*

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_USE_POLLING_FILE_WATCHER=true \
    DOTNET_WATCH_RESTART_ON_RUDE_EDIT=1 \
    ASPNETCORE_ENVIRONMENT=Development \
    ASPNETCORE_URLS=http://0.0.0.0:5090 \
    ASPNETCORE_HTTP_PORTS= \
    HOME=/home/dev \
    DOTNET_CLI_HOME=/home/dev \
    NUGET_PACKAGES=/home/dev/.nuget/packages \
    PATH="/opt/dotnet-tools:${PATH}"

RUN dotnet tool install dotnet-ef --tool-path /opt/dotnet-tools \
    # dev.sh runs the container as the host user (--userns=keep-id), so these
    # must be writable by any uid; named volumes inherit these permissions.
    && mkdir -p /home/dev/.nuget/packages /data \
    && chmod -R 0777 /home/dev /data

WORKDIR /src
EXPOSE 5090
CMD ["dotnet", "watch", "--project", "src/Concerts.Api", "--non-interactive"]

# ---- build: restore + publish ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /build
COPY src/Concerts.Api/Concerts.Api.csproj src/Concerts.Api/
# only for the server's system: the graphics library comes with 500 MB for all the others
RUN dotnet restore src/Concerts.Api/Concerts.Api.csproj -r linux-x64
COPY src/Concerts.Api/ src/Concerts.Api/
RUN dotnet publish src/Concerts.Api/Concerts.Api.csproj -c Release -r linux-x64 --self-contained false -o /app --no-restore /p:UseAppHost=false

# ---- runtime: what runs on the server (default target) ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .

# The aspnet image's non-root "app" user owns /data, so a fresh named volume does too.
RUN mkdir -p /data && chown app:app /data
VOLUME /data

ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    ConnectionStrings__Concerts="Data Source=/data/concerts.db" \
    DataProtection__KeysPath=/data/keys \
    Photos__Path=/data/photos \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

USER app
EXPOSE 8080
# Extra args run CLI commands instead of the web server, e.g. `seed` or `create-user raul`.
ENTRYPOINT ["dotnet", "Concerts.Api.dll"]
