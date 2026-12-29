using System.Security.Cryptography;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Ocpp16.Configuration;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Medinilla.Core.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Ocpp16.Services;

public sealed class Ocpp16ConfigurationOperations(
    IOcpp16ConfigurationStore store,
    [FromKeyedServices(OcppProtocols.Ocpp16)] IOcppCallRouter router,
    IChargerCredentialRotationService rotations) : IOcpp16ConfigurationOperations
{
    public Task GetConfigurationAsync(
        string clientIdentifier,
        IReadOnlyList<string>? keys,
        string messageId)
    {
        ValidateKeys(keys);
        return SubmitAsync(
            clientIdentifier,
            new OcppCallRequest(
                messageId,
                OcppActionNames.GetConfiguration,
                OcppPayloadSerializer.SerializePayload(new GetConfigurationRequest
                {
                    Key = keys?.ToList(),
                })));
    }

    public async Task ChangeConfigurationAsync(
        string clientIdentifier,
        string key,
        string value,
        string messageId)
    {
        ValidateKey(key, nameof(key));
        ValidateValue(value);
        if (ConfigurationKeyNames.IsAuthorizationKey(key))
        {
            throw new InvalidChargerCommandException(
                $"{ConfigurationKeyNames.AuthorizationKey} cannot be changed through ChangeConfiguration " +
                $"for OCPP protocol '{OcppProtocols.Ocpp16}'; use {ConfigurationKeyNames.RotateAuthorizationKey}.");
        }

        var request = new OcppCallRequest(
            messageId,
            OcppActionNames.ChangeConfiguration,
            OcppPayloadSerializer.SerializePayload(new ChangeConfigurationRequest
            {
                Key = key,
                Value = value,
            }));

        await store.StorePendingChangeAsync(clientIdentifier, messageId, key, value);
        try
        {
            await router.SubmitCallAsync(clientIdentifier, request);
        }
        catch
        {
            await store.RemovePendingChangeAsync(clientIdentifier, messageId);
            throw;
        }
    }

    public Task UnlockConnectorAsync(string clientIdentifier, int connectorId, string messageId)
    {
        if (connectorId < 1)
        {
            throw new InvalidChargerCommandException(
                $"connector_id must be at least 1 for OCPP protocol '{OcppProtocols.Ocpp16}'.");
        }

        return SubmitAsync(
            clientIdentifier,
            new OcppCallRequest(
                messageId,
                OcppActionNames.UnlockConnector,
                OcppPayloadSerializer.SerializePayload(new UnlockConnectorRequest
                {
                    ConnectorId = connectorId,
                })));
    }

    public Task ChangeAvailabilityAsync(
        string clientIdentifier,
        int connectorId,
        AvailabilityTypeEnum type,
        string messageId)
    {
        if (connectorId < 0)
        {
            throw new InvalidChargerCommandException(
                $"connector_id must be at least 0 for OCPP protocol '{OcppProtocols.Ocpp16}'.");
        }

        if (!Enum.IsDefined(type))
        {
            throw new InvalidChargerCommandException(
                $"type must be 'Inoperative' or 'Operative' for OCPP protocol '{OcppProtocols.Ocpp16}'.");
        }

        return SubmitAsync(
            clientIdentifier,
            new OcppCallRequest(
                messageId,
                OcppActionNames.ChangeAvailability,
                OcppPayloadSerializer.SerializePayload(new ChangeAvailabilityRequest
                {
                    ConnectorId = connectorId,
                    Type = type,
                })));
    }

    public Task ClearCacheAsync(string clientIdentifier, string messageId) =>
        SubmitAsync(
            clientIdentifier,
            new OcppCallRequest(
                messageId,
                OcppActionNames.ClearCache,
                OcppPayloadSerializer.SerializePayload(new ClearCacheRequest())));

    public async Task RotateAuthorizationKeyAsync(
        string clientIdentifier,
        bool replacePending,
        string messageId)
    {
        var key = RandomNumberGenerator.GetBytes(20);
        var request = new OcppCallRequest(
            messageId,
            OcppActionNames.ChangeConfiguration,
            OcppPayloadSerializer.SerializePayload(new ChangeConfigurationRequest
            {
                Key = ConfigurationKeyNames.AuthorizationKey,
                Value = Convert.ToHexString(key).ToLowerInvariant(),
            }));

        // Checked first, because replacing a pending key that the charger already took locks it out.
        await router.EnsureReachableAsync(clientIdentifier, request);
        await rotations.StartRotationAsync(
            clientIdentifier,
            key,
            messageId,
            replacePending);

        try
        {
            await router.SubmitCallAsync(clientIdentifier, request);
        }
        catch (ChargerNotConnectedException)
        {
            await rotations.CancelPendingRotationAsync(
                clientIdentifier,
                messageId,
                CancellationToken.None);
            throw;
        }
        catch (OcppProtocolNotSupportedException)
        {
            await rotations.CancelPendingRotationAsync(
                clientIdentifier,
                messageId,
                CancellationToken.None);
            throw;
        }
    }

    public Task<IReadOnlyList<StoredConfigurationEntry>> ListStoredConfigurationAsync(
        string clientIdentifier) =>
        store.ListStoredConfigurationAsync(clientIdentifier);

    private static void ValidateKeys(IReadOnlyList<string>? keys)
    {
        if (keys is null)
        {
            return;
        }

        foreach (var key in keys)
        {
            if (key is null)
            {
                throw new InvalidChargerCommandException(
                    $"key must not be null for OCPP protocol '{OcppProtocols.Ocpp16}'.");
            }
            ValidateKey(key, "key");
        }
    }

    private static void ValidateKey(string key, string field)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidChargerCommandException(
                $"{field} must not be empty for OCPP protocol '{OcppProtocols.Ocpp16}'.");
        }

        if (key.Length > ConfigurationKeyNames.MaxKeyLength)
        {
            throw new InvalidChargerCommandException(
                $"{field} must be at most {ConfigurationKeyNames.MaxKeyLength} characters " +
                $"for OCPP protocol '{OcppProtocols.Ocpp16}'.");
        }
    }

    private static void ValidateValue(string value)
    {
        if (value.Length > ConfigurationKeyNames.MaxValueLength)
        {
            throw new InvalidChargerCommandException(
                $"value must be at most {ConfigurationKeyNames.MaxValueLength} characters " +
                $"for OCPP protocol '{OcppProtocols.Ocpp16}'.");
        }
    }

    private Task SubmitAsync(string clientIdentifier, OcppCallRequest request) =>
        router.SubmitCallAsync(clientIdentifier, request);
}
