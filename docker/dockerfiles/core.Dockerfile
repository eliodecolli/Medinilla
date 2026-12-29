# Builds Medinilla.Core.Service (core gRPC service).
# docker build -f docker/dockerfiles/core.Dockerfile -t medinilla/core:dev src
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json dotnet-tools.json ./
COPY Core/Medinilla.Core.Abstractions/Medinilla.Core.Abstractions.csproj Core/Medinilla.Core.Abstractions/
COPY Core/Medinilla.Logging/Medinilla.Logging.csproj Core/Medinilla.Logging/
COPY Core/Medinilla.Core/Medinilla.Core.csproj Core/Medinilla.Core/
COPY Core/Medinilla.Core.Ocpp201/Medinilla.Core.Ocpp201.csproj Core/Medinilla.Core.Ocpp201/
COPY Core/Medinilla.Core.Ocpp16/Medinilla.Core.Ocpp16.csproj Core/Medinilla.Core.Ocpp16/
COPY Core/Medinilla.Transport.Redis/Medinilla.Transport.Redis.csproj Core/Medinilla.Transport.Redis/
COPY Core/Medinilla.Adapters.Grpc.Contracts/Medinilla.Adapters.Grpc.Contracts.csproj Core/Medinilla.Adapters.Grpc.Contracts/
COPY Core/Medinilla.Adapters.Grpc/Medinilla.Adapters.Grpc.csproj Core/Medinilla.Adapters.Grpc/
COPY Services/Medinilla.Core.Service/Medinilla.Core.Service.csproj Services/Medinilla.Core.Service/

RUN dotnet restore Services/Medinilla.Core.Service/Medinilla.Core.Service.csproj

COPY . .
RUN dotnet publish Services/Medinilla.Core.Service/Medinilla.Core.Service.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ENV ASPNETCORE_ENVIRONMENT=Production
ENV Kestrel__Endpoints__gRPC__Url=http://0.0.0.0:5005
WORKDIR /app
COPY --from=build --chown=app:app /app/publish ./
USER app
EXPOSE 5005
ENTRYPOINT ["dotnet", "Medinilla.Core.Service.dll"]
