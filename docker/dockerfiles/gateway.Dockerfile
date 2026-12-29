# Builds Medinilla.Core.WebApi (gateway).
# docker build -f docker/dockerfiles/gateway.Dockerfile -t medinilla/gateway:dev src
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json dotnet-tools.json ./
COPY Core/Medinilla.Core.Abstractions/Medinilla.Core.Abstractions.csproj Core/Medinilla.Core.Abstractions/
COPY Core/Medinilla.Logging/Medinilla.Logging.csproj Core/Medinilla.Logging/
COPY Core/Medinilla.Gateway/Medinilla.Gateway.csproj Core/Medinilla.Gateway/
COPY Core/Medinilla.Sequencing/Medinilla.Sequencing.csproj Core/Medinilla.Sequencing/
COPY Core/Medinilla.Transport.Redis/Medinilla.Transport.Redis.csproj Core/Medinilla.Transport.Redis/
COPY Services/Medinilla.Core.WebApi/Medinilla.Core.WebApi.csproj Services/Medinilla.Core.WebApi/

RUN dotnet restore Services/Medinilla.Core.WebApi/Medinilla.Core.WebApi.csproj

COPY . .
RUN dotnet publish Services/Medinilla.Core.WebApi/Medinilla.Core.WebApi.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ENV ASPNETCORE_ENVIRONMENT=Production
WORKDIR /app
COPY --from=build --chown=app:app /app/publish ./
USER app
EXPOSE 5033
ENTRYPOINT ["dotnet", "Medinilla.Core.WebApi.dll"]
