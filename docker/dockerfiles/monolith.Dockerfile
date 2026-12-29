# Builds Medinilla.Monolith (combined gateway, gRPC service and webhooks).
# docker build -f docker/dockerfiles/monolith.Dockerfile -t medinilla/monolith:dev src
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json dotnet-tools.json ./
COPY Core/Medinilla.Core.Abstractions/Medinilla.Core.Abstractions.csproj Core/Medinilla.Core.Abstractions/
COPY Core/Medinilla.Logging/Medinilla.Logging.csproj Core/Medinilla.Logging/
COPY Core/Medinilla.Core/Medinilla.Core.csproj Core/Medinilla.Core/
COPY Core/Medinilla.Core.Ocpp201/Medinilla.Core.Ocpp201.csproj Core/Medinilla.Core.Ocpp201/
COPY Core/Medinilla.Core.Ocpp16/Medinilla.Core.Ocpp16.csproj Core/Medinilla.Core.Ocpp16/
COPY Core/Medinilla.Gateway/Medinilla.Gateway.csproj Core/Medinilla.Gateway/
COPY Core/Medinilla.Sequencing/Medinilla.Sequencing.csproj Core/Medinilla.Sequencing/
COPY Core/Medinilla.Transport.InProcess/Medinilla.Transport.InProcess.csproj Core/Medinilla.Transport.InProcess/
COPY Core/Medinilla.Transport.Webhooks/Medinilla.Transport.Webhooks.csproj Core/Medinilla.Transport.Webhooks/
COPY Core/Medinilla.Adapters.Grpc.Contracts/Medinilla.Adapters.Grpc.Contracts.csproj Core/Medinilla.Adapters.Grpc.Contracts/
COPY Core/Medinilla.Adapters.Grpc/Medinilla.Adapters.Grpc.csproj Core/Medinilla.Adapters.Grpc/
COPY Services/Medinilla.Monolith/Medinilla.Monolith.csproj Services/Medinilla.Monolith/

RUN dotnet restore Services/Medinilla.Monolith/Medinilla.Monolith.csproj

COPY . .
RUN dotnet publish Services/Medinilla.Monolith/Medinilla.Monolith.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ENV ASPNETCORE_ENVIRONMENT=Production
WORKDIR /app
COPY --from=build --chown=app:app /app/publish ./
RUN mkdir logs && chown app:app logs
USER app
EXPOSE 5033 5005
ENTRYPOINT ["dotnet", "Medinilla.Monolith.dll"]
