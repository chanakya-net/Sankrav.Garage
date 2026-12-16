# syntax=docker/dockerfile:1.7
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
WORKDIR /src

COPY global.json Directory.Build.props Directory.Build.targets Directory.Packages.props ./
COPY scripts/quality/SourceSizeAnalyzer.cs scripts/quality/SourceSizeAnalyzer.cs
COPY src/backend/sankrav-garage/Sankrav.Garage.Domain/Sankrav.Garage.Domain.csproj src/backend/sankrav-garage/Sankrav.Garage.Domain/
COPY src/backend/sankrav-garage/Sankrav.Garage.Application/Sankrav.Garage.Application.csproj src/backend/sankrav-garage/Sankrav.Garage.Application/
COPY src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/Sankrav.Garage.Infrastructure.csproj src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/
COPY src/backend/sankrav-garage/Sankrav.Garage.Api/Sankrav.Garage.Api.csproj src/backend/sankrav-garage/Sankrav.Garage.Api/

RUN RID="linux-${TARGETARCH:-x64}" && [ "${TARGETARCH}" = "amd64" ] && RID="linux-x64" || true \
    && dotnet restore src/backend/sankrav-garage/Sankrav.Garage.Api/Sankrav.Garage.Api.csproj -r "$RID"

COPY src/backend/sankrav-garage/ src/backend/sankrav-garage/

ENV ConnectionStrings__GarageDatabase="Host=localhost;Database=codegen;Username=codegen;Password=codegen"
ENV Jwt__SigningKey="build-time-codegen-only-signing-key-not-for-runtime-use"
ENV ASPNETCORE_ENVIRONMENT="Development"

RUN dotnet run --project src/backend/sankrav-garage/Sankrav.Garage.Api/Sankrav.Garage.Api.csproj \
      --no-launch-profile -c Release -p:RunAnalyzers=false -- codegen write

RUN RID="linux-${TARGETARCH:-x64}" && [ "${TARGETARCH}" = "amd64" ] && RID="linux-x64" || true \
    && dotnet publish src/backend/sankrav-garage/Sankrav.Garage.Api/Sankrav.Garage.Api.csproj \
      -c Release -r "$RID" --no-self-contained -o /app/publish \
      -p:UseAppHost=false -p:SatelliteResourceLanguages=en -p:RunAnalyzers=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends curl libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish ./
ENV ASPNETCORE_ENVIRONMENT=Production
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Sankrav.Garage.Api.dll"]
