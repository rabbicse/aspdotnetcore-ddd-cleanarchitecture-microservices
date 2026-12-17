# syntax=docker/dockerfile:1
# Build context: this folder (microservices/Accounting). One build, two images:
#   docker build -t accounting-api --target api .         # Accounting.API (the last stage, the default)
#   docker build -t accounting-worker --target worker .   # Accounting.Worker, the Kafka consumers
#
# Debian-based runtime images: the Kafka client (librdkafka) needs glibc, so do not switch to Alpine.
# The images have no curl; the health check speaks HTTP over bash's /dev/tcp.

# ---- project files only ---------------------------------------------------------------------
# Copies every *.csproj without listing them, so adding a project never breaks the image build.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS projects
WORKDIR /src
COPY src/ src/
RUN find src -type f ! -name '*.csproj' -delete && find src -type d -empty -delete

# ---- build ----------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first so the layer is cached until a project file or a package version changes.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY --from=projects /src/src/ src/
RUN dotnet restore src/Presentation/Accounting.API/Accounting.API.csproj \
 && dotnet restore src/Presentation/Accounting.Worker/Accounting.Worker.csproj

COPY src/ src/
RUN dotnet publish src/Presentation/Accounting.API/Accounting.API.csproj \
      --configuration Release --no-restore --output /app/api /p:UseAppHost=false \
 && dotnet publish src/Presentation/Accounting.Worker/Accounting.Worker.csproj \
      --configuration Release --no-restore --output /app/worker /p:UseAppHost=false

# ---- worker runtime -------------------------------------------------------------------------
# The ASP.NET image: the worker is a web host so it can answer /health/live.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS worker
WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Docker \
    DOTNET_EnableDiagnostics=0

COPY --from=build /app/worker .

# Run as the non-root "app" user that ships with the image.
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=3s --start-period=20s --retries=5 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/live HTTP/1.1\\r\\nHost: localhost\\r\\nConnection: close\\r\\n\\r\\n' >&3 && head -n 1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "Accounting.Worker.dll"]

# ---- API runtime (the default target) -------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Docker \
    DOTNET_EnableDiagnostics=0

COPY --from=build /app/api .

USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=3s --start-period=20s --retries=5 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/live HTTP/1.1\\r\\nHost: localhost\\r\\nConnection: close\\r\\n\\r\\n' >&3 && head -n 1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "Accounting.API.dll"]
