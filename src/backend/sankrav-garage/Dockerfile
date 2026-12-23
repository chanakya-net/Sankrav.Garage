# syntax=docker/dockerfile:1.7
# Base images are pinned by digest (the same digests as Sankrav Retail) so two builds
# of one commit produce the same image. Refresh them deliberately, in a reviewed commit.
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d AS build
WORKDIR /src

COPY src/backend/NuGet.Config src/backend/NuGet.Config
COPY eng/identity/ eng/identity/
COPY eng/messaging/ eng/messaging/
COPY eng/verify-identity.sh eng/verify-messaging.sh eng/
RUN bash eng/verify-identity.sh && bash eng/verify-messaging.sh
COPY src/.editorconfig src/.editorconfig
COPY src/backend/global.json src/backend/Directory.Build.props src/backend/Directory.Build.targets src/backend/Directory.Packages.props src/backend/
COPY scripts/quality/SourceSizeAnalyzer.cs scripts/quality/SourceSizeAnalyzer.cs
COPY src/backend/sankrav-garage/Sankrav.Garage.Domain/Sankrav.Garage.Domain.csproj src/backend/sankrav-garage/Sankrav.Garage.Domain/
COPY src/backend/sankrav-garage/Sankrav.Garage.Application/Sankrav.Garage.Application.csproj src/backend/sankrav-garage/Sankrav.Garage.Application/
COPY src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/Sankrav.Garage.Infrastructure.csproj src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/
COPY src/backend/sankrav-garage/Sankrav.Garage.Api/Sankrav.Garage.Api.csproj src/backend/sankrav-garage/Sankrav.Garage.Api/

ARG TARGETARCH
RUN case "$TARGETARCH" in \
        amd64) echo linux-x64 ;; \
        arm64) echo linux-arm64 ;; \
        *) echo "Unsupported architecture: $TARGETARCH" >&2; exit 1 ;; \
    esac > /tmp/rid
RUN dotnet restore --configfile src/backend/NuGet.Config -r "$(cat /tmp/rid)" src/backend/sankrav-garage/Sankrav.Garage.Api/Sankrav.Garage.Api.csproj

COPY src/backend/sankrav-garage/ src/backend/sankrav-garage/

# The solution build runs every analyzer; image builds skip them.
ENV RunAnalyzers=false

# Wolverine codegen builds the host but never connects. These non-secret values live
# only in the discarded build stage.
ENV ConnectionStrings__GarageDatabase="Host=localhost;Database=codegen;Username=codegen;Password=codegen" \
    Jwt__SigningKey="build-time-codegen-only-signing-key-not-for-runtime-use" \
    Documents__AccessCodeHmacKey="build-time-codegen-only-document-hmac-key-32chars" \
    ASPNETCORE_ENVIRONMENT="Development"

WORKDIR /src/src/backend/sankrav-garage/Sankrav.Garage.Api
RUN dotnet run --no-launch-profile --no-restore -c Release -- codegen write \
    && dotnet publish Sankrav.Garage.Api.csproj --no-restore -c Release -r "$(cat /tmp/rid)" --no-self-contained \
        -o /app/publish -p:UseAppHost=false -p:SatelliteResourceLanguages=en

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:ec42ae2b180bd5ac1bb71d9aa746edacde13428a75ebc4d859917742a63edc30 AS runtime
WORKDIR /app

# libgssapi-krb5-2 is a PostgreSQL connectivity dependency; curl serves the health check.
# The glibc upgrade matches the Retail image on the same pinned base.
# The base ships a standalone Pebble supervisor; this container launches its entrypoint directly.
RUN rm -f /usr/bin/pebble \
    && apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends libgssapi-krb5-2 curl \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends --only-upgrade \
        libc-bin libc-gconv-modules-extra libc6 login.defs passwd \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish ./

ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS="8080;8081"

# An empty named volume inherits ownership from this mount point on first use.
RUN mkdir -p /var/garage-keys && chown "$APP_UID:$APP_UID" /var/garage-keys && chmod 700 /var/garage-keys

EXPOSE 8080 8081

# APP_UID is the non-root account the .NET base image ships. The schema belongs to
# the migration job, so the runtime never needs a privilege it cannot get back.
USER $APP_UID

ENTRYPOINT ["dotnet", "Sankrav.Garage.Api.dll"]
