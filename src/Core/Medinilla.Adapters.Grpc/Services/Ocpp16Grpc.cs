using System.Text;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Medinilla.Adapters.Grpc.Contracts;
using Medinilla.Adapters.Grpc.Contracts.Service;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Adapters.Grpc.Services;

internal sealed class Ocpp16Grpc(
    ILogger<Ocpp16Grpc> log,
    IServiceProvider serviceProvider) : Ocpp16Service.Ocpp16ServiceBase
{
    private Error NotConnectedError(ChargerNotConnectedException ex, string actionName)
    {
        log.LogWarning("{ci}: {an}: charger is not connected", ex.ClientIdentifier, actionName);

        var callError = new OcppCallError(
            "-1",
            OcppCallError.ErrorCodes.GenericError,
            $"NotConnected: {ex.Message}");

        return new Error
        {
            HasError = true,
            Message = Encoding.UTF8.GetString(callError.ToByteArray()),
        };
    }

    public override async Task<GetConfigurationResponse> GetConfiguration(
        GetConfigurationRequest request,
        ServerCallContext context)
    {
        var messageId = Guid.NewGuid().ToString();
        var error = await ExecuteAsync(
            OcppActionNames.GetConfiguration,
            request.ClientIdentifier,
            messageId,
            operations => operations.GetConfigurationAsync(
                request.ClientIdentifier,
                request.Key.Count == 0 ? null : request.Key.ToList(),
                messageId));
        return new GetConfigurationResponse
        {
            CorrelationId = messageId,
            Error = error,
        };
    }

    public override async Task<ChangeConfigurationResponse> ChangeConfiguration(
        ChangeConfigurationRequest request,
        ServerCallContext context)
    {
        var messageId = Guid.NewGuid().ToString();
        var error = await ExecuteAsync(
            OcppActionNames.ChangeConfiguration,
            request.ClientIdentifier,
            messageId,
            operations => operations.ChangeConfigurationAsync(
                request.ClientIdentifier,
                request.Key,
                request.Value,
                messageId));
        return new ChangeConfigurationResponse
        {
            CorrelationId = messageId,
            Error = error,
        };
    }

    public override async Task<UnlockConnectorResponse> UnlockConnector(
        UnlockConnectorRequest request,
        ServerCallContext context)
    {
        var messageId = Guid.NewGuid().ToString();
        var error = await ExecuteAsync(
            OcppActionNames.UnlockConnector,
            request.ClientIdentifier,
            messageId,
            operations => operations.UnlockConnectorAsync(
                request.ClientIdentifier,
                request.ConnectorId,
                messageId));
        return new UnlockConnectorResponse
        {
            CorrelationId = messageId,
            Error = error,
        };
    }

    public override async Task<ChangeAvailabilityResponse> ChangeAvailability(
        ChangeAvailabilityRequest request,
        ServerCallContext context)
    {
        var messageId = Guid.NewGuid().ToString();
        var error = await ExecuteAsync(
            OcppActionNames.ChangeAvailability,
            request.ClientIdentifier,
            messageId,
            operations => operations.ChangeAvailabilityAsync(
                request.ClientIdentifier,
                request.ConnectorId,
                MapAvailabilityType(request.Type),
                messageId));
        return new ChangeAvailabilityResponse
        {
            CorrelationId = messageId,
            Error = error,
        };
    }

    public override async Task<ClearCacheResponse> ClearCache(
        ClearCacheRequest request,
        ServerCallContext context)
    {
        var messageId = Guid.NewGuid().ToString();
        var error = await ExecuteAsync(
            OcppActionNames.ClearCache,
            request.ClientIdentifier,
            messageId,
            operations => operations.ClearCacheAsync(request.ClientIdentifier, messageId));
        return new ClearCacheResponse
        {
            CorrelationId = messageId,
            Error = error,
        };
    }

    public override async Task<RotateAuthorizationKeyResponse> RotateAuthorizationKey(
        RotateAuthorizationKeyRequest request,
        ServerCallContext context)
    {
        var messageId = Guid.NewGuid().ToString();
        var error = await ExecuteAsync(
            OcppActionNames.ChangeConfiguration,
            request.ClientIdentifier,
            messageId,
            operations => operations.RotateAuthorizationKeyAsync(
                request.ClientIdentifier,
                request.ReplacePending,
                messageId));
        return new RotateAuthorizationKeyResponse
        {
            CorrelationId = messageId,
            Error = error,
        };
    }

    public override async Task<ListStoredConfigurationResponse> ListStoredConfiguration(
        ListStoredConfigurationRequest request,
        ServerCallContext context)
    {
        var messageId = Guid.NewGuid().ToString();
        try
        {
            log.LogInformation(
                "Request: {an} msgId={mi} ci={ci}",
                "ListStoredConfiguration",
                messageId,
                request.ClientIdentifier);

            using var scope = serviceProvider.CreateScope();
            var operations = scope.ServiceProvider.GetRequiredService<IOcpp16ConfigurationOperations>();
            var stored = await operations.ListStoredConfigurationAsync(request.ClientIdentifier);

            var response = new ListStoredConfigurationResponse
            {
                CorrelationId = messageId,
                Error = new Error { HasError = false },
            };
            response.ConfigurationKey.AddRange(stored.Select(MapStoredConfigurationKey));
            return response;
        }
        catch (Exception e)
        {
            log.LogError(
                "{ci}: ListStoredConfiguration: Error: {msg}",
                request.ClientIdentifier,
                e.Message);
            return new ListStoredConfigurationResponse
            {
                CorrelationId = messageId,
                Error = new Error
                {
                    HasError = true,
                    Message = e.Message,
                },
            };
        }
    }

    private async Task<Error> ExecuteAsync(
        string actionName,
        string clientIdentifier,
        string messageId,
        Func<IOcpp16ConfigurationOperations, Task> action)
    {
        try
        {
            log.LogInformation(
                "Request: {an} msgId={mi} ci={ci}",
                actionName,
                messageId,
                clientIdentifier);

            using var scope = serviceProvider.CreateScope();
            var operations = scope.ServiceProvider.GetRequiredService<IOcpp16ConfigurationOperations>();
            await action(operations);
            return new Error { HasError = false };
        }
        catch (ChargerNotConnectedException e)
        {
            return NotConnectedError(e, actionName);
        }
        catch (OcppProtocolNotSupportedException e)
        {
            log.LogWarning("{ci}: {an}: {msg}", clientIdentifier, actionName, e.Message);
            return new Error
            {
                HasError = true,
                Message = e.Message,
            };
        }
        catch (ProvisioningConflictException e)
        {
            log.LogWarning("{ci}: {an}: {msg}", clientIdentifier, actionName, e.Message);
            return new Error
            {
                HasError = true,
                Message = e.Message,
            };
        }
        catch (InvalidChargerCommandException e)
        {
            log.LogWarning("{ci}: {an}: {msg}", clientIdentifier, actionName, e.Message);
            return new Error
            {
                HasError = true,
                Message = e.Message,
            };
        }
        catch (AggregateRootNotFoundException e)
        {
            log.LogWarning("{ci}: {an}: {msg}", clientIdentifier, actionName, e.Message);
            return new Error
            {
                HasError = true,
                Message = "Charging station not found.",
            };
        }
        catch (Exception e)
        {
            log.LogError("{ci}: {an}: Error: {msg}", clientIdentifier, actionName, e.Message);
            return new Error
            {
                HasError = true,
                Message = e.Message,
            };
        }
    }

    private static AvailabilityTypeEnum MapAvailabilityType(AvailabilityType type) => type switch
    {
        AvailabilityType.Operative => AvailabilityTypeEnum.Operative,
        AvailabilityType.Inoperative => AvailabilityTypeEnum.Inoperative,
        _ => throw new InvalidChargerCommandException(
            $"type must be 'Inoperative' or 'Operative' for OCPP protocol '{OcppProtocols.Ocpp16}'."),
    };

    private static StoredConfigurationKey MapStoredConfigurationKey(StoredConfigurationEntry entry)
    {
        var mapped = new StoredConfigurationKey
        {
            Key = entry.Key,
            ReadOnly = entry.ReadOnly,
            RebootRequired = entry.RebootRequired,
            UpdatedAt = Timestamp.FromDateTime(ToUtc(entry.UpdatedAt)),
        };
        if (entry.Value is not null)
        {
            mapped.Value = entry.Value;
        }
        return mapped;
    }

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
