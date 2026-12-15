# syntax=docker/dockerfile:1
# Build context: this folder (microservices/KYC).  docker build -t kyc-api .
# devops/compose/compose.yml builds it the same way.

# ---- project files only ---------------------------------------------------------------------
# Copies every *.csproj without listing them, so adding a project never breaks the image build.
# This stage re-runs on any source change, but its output only changes when a project file does,
# so the restore layer below stays cached.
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
RUN dotnet restore src/Presentation/KYC.API/KYC.API.csproj

COPY src/ src/
RUN dotnet publish src/Presentation/KYC.API/KYC.API.csproj \
      --configuration Release --no-restore --output /app/publish /p:UseAppHost=false

# ---- runtime --------------------------------------------------------------------------------
# Debian-based image: the Kafka client (librdkafka) needs glibc, so do not switch to Alpine.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Docker \
    DOTNET_EnableDiagnostics=0

COPY --from=build /app/publish .

# Run as the non-root "app" user that ships with the image.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "KYC.API.dll"]
