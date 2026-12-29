# Builds the EF Core migrations bundle for Medinilla.Persistence.
# docker build -f docker/dockerfiles/migrator.Dockerfile -t medinilla/migrator:dev src
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

COPY global.json dotnet-tools.json ./
COPY Core/Medinilla.Core.Abstractions/Medinilla.Core.Abstractions.csproj Core/Medinilla.Core.Abstractions/
COPY Core/Medinilla.Core/Medinilla.Core.csproj Core/Medinilla.Core/
COPY Core/Medinilla.Core.Ocpp201/Medinilla.Core.Ocpp201.csproj Core/Medinilla.Core.Ocpp201/
COPY Core/Medinilla.Core.Ocpp16/Medinilla.Core.Ocpp16.csproj Core/Medinilla.Core.Ocpp16/
COPY Core/Medinilla.Persistence/Medinilla.Persistence.csproj Core/Medinilla.Persistence/

RUN dotnet tool restore
RUN dotnet restore Core/Medinilla.Persistence/Medinilla.Persistence.csproj

COPY . .
RUN case "$TARGETARCH" in \
        amd64) RID=linux-x64 ;; \
        arm64) RID=linux-arm64 ;; \
        *) echo "unsupported arch $TARGETARCH" >&2; exit 1 ;; \
    esac && \
    dotnet ef migrations bundle \
    --project Core/Medinilla.Persistence/Medinilla.Persistence.csproj \
    --startup-project Core/Medinilla.Persistence/Medinilla.Persistence.csproj \
    --context MedinillaOcppDbContext \
    --target-runtime "$RID" \
    -o /out/efbundle --force

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
ENV ASPNETCORE_ENVIRONMENT=Production
WORKDIR /app
COPY --from=build --chown=app:app /out/ ./
USER app
ENTRYPOINT ["/bin/sh", "-ec", "if [ -z \"$MEDINILLA_CONNECTION_STRING\" ]; then echo 'MEDINILLA_CONNECTION_STRING is not set' >&2; exit 1; fi; exec ./efbundle --connection \"$MEDINILLA_CONNECTION_STRING\""]
