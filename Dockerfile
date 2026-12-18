# Build context: the repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore first, so a code-only change reuses the package layer.
COPY global.json nuget.config ./
COPY src/NordicHearthClose.Api/NordicHearthClose.Api.csproj src/NordicHearthClose.Api/
RUN dotnet restore src/NordicHearthClose.Api/NordicHearthClose.Api.csproj

COPY src/NordicHearthClose.Api/ src/NordicHearthClose.Api/
RUN dotnet publish src/NordicHearthClose.Api/NordicHearthClose.Api.csproj \
    --configuration Release --no-restore --output /app -p:UseAppHost=false

# The default .NET 10 image is Ubuntu 24.04 with ICU and time zone data (Europe/Oslo).
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .

# Non-root user defined by the base image.
USER $APP_UID

# Render sets PORT (10000 by default). ASP.NET Core does not read PORT, so it is passed on as
# ASPNETCORE_HTTP_PORTS, which listens on all interfaces. exec makes dotnet PID 1, so it
# receives SIGTERM and shuts down cleanly.
EXPOSE 10000
ENTRYPOINT ["/bin/sh", "-c", "ASPNETCORE_HTTP_PORTS=\"${PORT:-10000}\" exec dotnet NordicHearthClose.Api.dll"]
