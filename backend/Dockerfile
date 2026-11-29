# syntax=docker/dockerfile:1
# Multi-stage image for the API (DEL-02, research R20): SDK build stage, chiseled runtime that runs as the
# non-root "app" user and has no shell or package manager. No secrets are copied or baked in; settings
# such as Database__ConnectionString come from the environment at run time.
# Build from the repository root: docker build -f backend/Dockerfile -t acme-ticketing-api:local .
# The context is the root so the shared .editorconfig (analyzer severities) applies, as in CI;
# Dockerfile.dockerignore limits what is sent.

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d AS build
ARG SOURCE_REVISION=local
WORKDIR /src

# Restore first, from the project and lock files only, so the layer is cached until a dependency changes.
COPY .editorconfig ./
COPY backend/global.json backend/Directory.Build.props backend/Directory.Packages.props ./
COPY backend/src/Acme.Ticketing.Domain/Acme.Ticketing.Domain.csproj backend/src/Acme.Ticketing.Domain/packages.lock.json src/Acme.Ticketing.Domain/
COPY backend/src/Acme.Ticketing.Application/Acme.Ticketing.Application.csproj backend/src/Acme.Ticketing.Application/packages.lock.json src/Acme.Ticketing.Application/
COPY backend/src/Acme.Ticketing.Infrastructure/Acme.Ticketing.Infrastructure.csproj backend/src/Acme.Ticketing.Infrastructure/packages.lock.json src/Acme.Ticketing.Infrastructure/
COPY backend/src/Acme.Ticketing.Api/Acme.Ticketing.Api.csproj backend/src/Acme.Ticketing.Api/packages.lock.json src/Acme.Ticketing.Api/
RUN dotnet restore src/Acme.Ticketing.Api/Acme.Ticketing.Api.csproj --locked-mode

COPY backend/src/ src/
RUN dotnet publish src/Acme.Ticketing.Api/Acme.Ticketing.Api.csproj \
      --configuration Release --no-restore --output /app/publish \
      -p:UseAppHost=false -p:SourceRevisionId=${SOURCE_REVISION}

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled@sha256:bcdfe6b8e923ad3d05f01dfa805ab97c99d742823ce030856002a6db38122712 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "Acme.Ticketing.Api.dll"]
