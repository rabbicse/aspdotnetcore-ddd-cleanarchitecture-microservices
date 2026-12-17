# syntax=docker/dockerfile:1
# Build context: this folder (microservices/Gateway).
#   docker build -t gateway .
#
# The image has no curl; the health check speaks HTTP over bash's /dev/tcp.

# ---- build ----------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first so the layer is cached until a project file or a package version changes.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Gateway.API/Gateway.API.csproj src/Gateway.API/
RUN dotnet restore src/Gateway.API/Gateway.API.csproj

COPY src/ src/
RUN dotnet publish src/Gateway.API/Gateway.API.csproj \
      --configuration Release --no-restore --output /app /p:UseAppHost=false

# ---- runtime --------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS gateway
WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Docker \
    DOTNET_EnableDiagnostics=0

COPY --from=build /app .

# Run as the non-root "app" user that ships with the image.
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=3s --start-period=10s --retries=5 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/live HTTP/1.1\\r\\nHost: localhost\\r\\nConnection: close\\r\\n\\r\\n' >&3 && head -n 1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "Gateway.API.dll"]
