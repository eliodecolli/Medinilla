# Builds Medinilla.Webhooks.Service (webhooks worker).
# docker build -f docker/dockerfiles/webhooks.Dockerfile -t medinilla/webhooks:dev src
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json dotnet-tools.json ./
COPY Core/Medinilla.Core.Abstractions/Medinilla.Core.Abstractions.csproj Core/Medinilla.Core.Abstractions/
COPY Core/Medinilla.Logging/Medinilla.Logging.csproj Core/Medinilla.Logging/
COPY Core/Medinilla.Transport.Redis/Medinilla.Transport.Redis.csproj Core/Medinilla.Transport.Redis/
COPY Core/Medinilla.Transport.Webhooks/Medinilla.Transport.Webhooks.csproj Core/Medinilla.Transport.Webhooks/
COPY Services/Medinilla.Webhooks.Service/Medinilla.Webhooks.Service.csproj Services/Medinilla.Webhooks.Service/

RUN dotnet restore Services/Medinilla.Webhooks.Service/Medinilla.Webhooks.Service.csproj

COPY . .
RUN dotnet publish Services/Medinilla.Webhooks.Service/Medinilla.Webhooks.Service.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
ENV ASPNETCORE_ENVIRONMENT=Production
ENV DOTNET_ENVIRONMENT=Production
WORKDIR /app
COPY --from=build --chown=app:app /app/publish ./
RUN mkdir logs && chown app:app logs
USER app
ENTRYPOINT ["dotnet", "Medinilla.Webhooks.Service.dll"]
