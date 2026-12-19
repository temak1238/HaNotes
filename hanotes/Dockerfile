# Die App wird vorab mit `dotnet publish` (framework-abhängig, plattformunabhängig) nach ./app gebaut –
# von GitHub Actions (.github/workflows/release.yml) oder lokal von tools/Deploy-Local.ps1. HA braucht kein .NET-SDK.
ARG BUILD_FROM
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine

ARG BUILD_VERSION=dev
LABEL io.hass.type="addon" io.hass.version="${BUILD_VERSION}" \
      org.opencontainers.image.source="https://github.com/temak1238/HaNotes" \
      org.opencontainers.image.description="HaNotes – Notizen, Listen, Einkaufsliste und Zähler für Home Assistant" \
      org.opencontainers.image.licenses="MIT"

RUN apk add --no-cache icu-libs icu-data-full tzdata
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    HANOTES_URLS=http://0.0.0.0:8099 \
    ASPNETCORE_HTTP_PORTS=

WORKDIR /app
COPY app/ /app/

ENTRYPOINT ["dotnet", "/app/HaNotes.dll"]
