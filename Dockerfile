# Bold IDP server (ASP.NET Core, .NET 10).
# Build:  docker build -t boldidp-api .
# All settings come from environment variables (Database__Provider, Storage__Provider, ...). See deploy/DEPLOYMENT.md.

# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first (cached until a project file changes).
COPY Directory.Build.props ./
COPY src/BoldIdp.Api/BoldIdp.Api.csproj src/BoldIdp.Api/
COPY src/BoldIdp.Application/BoldIdp.Application.csproj src/BoldIdp.Application/
COPY src/BoldIdp.BackgroundJobs/BoldIdp.BackgroundJobs.csproj src/BoldIdp.BackgroundJobs/
COPY src/BoldIdp.Contracts/BoldIdp.Contracts.csproj src/BoldIdp.Contracts/
COPY src/BoldIdp.Domain/BoldIdp.Domain.csproj src/BoldIdp.Domain/
COPY src/BoldIdp.Infrastructure/BoldIdp.Infrastructure.csproj src/BoldIdp.Infrastructure/
COPY src/BoldIdp.SharedKernel/BoldIdp.SharedKernel.csproj src/BoldIdp.SharedKernel/
RUN dotnet restore src/BoldIdp.Api/BoldIdp.Api.csproj

COPY src/ src/
RUN dotnet publish src/BoldIdp.Api/BoldIdp.Api.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

# ---------- runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

# Native libraries used by Syncfusion PDF imaging and OCR on Linux (fonts, image codecs, Tesseract/Leptonica).
# Check this list against the Syncfusion OCR Linux/Docker guide for the Syncfusion version in use.
RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        libfontconfig1 libfreetype6 libgdiplus \
        libleptonica-dev libtesseract-dev \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app/publish .

# Syncfusion's Pdfium wrapper loads "libdl" (libdl.so); the runtime image only has libdl.so.2. /app is probed first by the
# .NET native loader, so link it there (and refresh the linker cache for the system fallback).
RUN lib="$(ls /lib/*-linux-gnu/libdl.so.2 /usr/lib/*-linux-gnu/libdl.so.2 2>/dev/null | head -n1)" \
    && test -n "$lib" \
    && ln -sf "$lib" /app/libdl.so \
    && ln -sf "$lib" "$(dirname "$lib")/libdl.so" \
    && ldconfig

# Local file storage lives on a volume; the app runs as the image's non-root user.
RUN mkdir -p /var/lib/boldidp/files && chown -R "$APP_UID" /var/lib/boldidp
VOLUME ["/var/lib/boldidp/files"]

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true \
    Storage__RootPath=/var/lib/boldidp/files

USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "BoldIdp.Api.dll"]
