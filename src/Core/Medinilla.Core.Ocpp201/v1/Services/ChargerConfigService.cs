using System.Collections.Immutable;
using Medinilla.Core.Ocpp201.Events;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models.ChargerConfig;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Constants;
using Medinilla.Core.Ocpp201.DataTypes.Core.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp201.v1.Services;

public sealed class ChargerConfigService(
    ILogger<ChargerConfigService> log,
    MedinillaOcppDbContext context,
    IApplicationEventEmitter eventEmitter,
    ChargerRegistrationCompletedEventMapper registrationEventMapper) : IChargerConfigService
{
    public async Task<ReportNotificationIngestionResult> IngestReport(string clientIdentifier, int requestId, int seqNumber, bool tbc, IEnumerable<ReportData> data)
    {
        log.LogInformation("[{ci}]: Ingesting charger report id={ri} notify seqNo={sn}", clientIdentifier, requestId, seqNumber);
        if (!await EnsureRequest(requestId, seqNumber))
        {
            log.LogError("[{ci}]: Invalid seqNo={sn} in report id={ri} notify", clientIdentifier, seqNumber, requestId);
            return ReportNotificationIngestionResult.InvalidSeqNo;
        }

        // now make sure that if this is the last report we have all the required parts
        var missing = await EnsurePieces(requestId, seqNumber);
        if (missing.Count > 0)
        {
            log.LogError("[{ci}]: Received last report id={ri} data but we're missing seq=[{m}]", clientIdentifier, requestId, string.Join(",", missing));
            return ReportNotificationIngestionResult.MissingSeq;
        }

        // alright we have our statuses registered - now update the fucking components
        try
        {
            var chargingStation = await context.GetChargingStation(clientIdentifier);
            context.ChangeTracker.LazyLoadingEnabled = false;

            foreach (var rd in data)
            {
                var shouldCreate = false;
                var component = await GetComponent(clientIdentifier, rd.Component.Name, rd.Component.Instance);
                if (component is null)
                {
                    component = new ChargerComponent()
                    {
                        ChargingStation = chargingStation,
                        ClientIdentifier = clientIdentifier,
                        ComponentName = rd.Component.Name,
                        ComponentInstance = rd.Component.Instance,
                    };
                    shouldCreate = true;
                }

                component.ComponentVariables ??= [];

                // now fetch the EVSE if needed
                EvseConnector? targetConnector = null;
                if (rd.Component.Evse is not null)
                {
                    var targetEvse = rd.Component.Evse;
                    var evse = chargingStation.EvseConnectors
                        .AsQueryable()
                        .FirstOrDefault(e =>
                            e.EvseId == targetEvse.Id &&
                            (!targetEvse.ConnectorId.HasValue || e.ConnectorId == targetEvse.ConnectorId.Value))
                        ?? await context.Set<EvseConnector>()
                            .FirstOrDefaultAsync(e =>
                                e.ChargingStationId == chargingStation.Id &&
                                e.EvseId == targetEvse.Id &&
                                (!targetEvse.ConnectorId.HasValue || e.ConnectorId == targetEvse.ConnectorId.Value));

                    // if we dont have this evse right now then just add it ? - let's go with yes for now
                    if (evse is null)
                    {
                        evse = new EvseConnector()
                        {
                            ChargingStationId = chargingStation.Id,
                            EvseId = rd.Component.Evse.Id,
                            ConnectorId = rd.Component.Evse.ConnectorId ?? 0,
                            ConnectorStatus = string.Empty,
                            ModifiedAt = DateTime.UtcNow,
                        };
                        chargingStation.EvseConnectors.Add(evse);
                    }

                    component.Connector = evse;
                    targetConnector = evse;
                }

                // now fill in the variables
                if (rd.VariableAttribute is not null)
                {
                    foreach (var attr in rd.VariableAttribute)
                    {
                        var variable = await GetOrCreateVariable(clientIdentifier, rd.Component.Name,
                            rd.Variable.Name, rd.Component.Instance, rd.Variable.Instance);
                        variable.AttributeType = attr.Type.HasValue
                            ? Enum.Parse<VariableAttributeType>(attr.Type.Value.ToString(), true)
                            : VariableAttributeType.Unkown;
                        variable.Mutability = attr.Mutability.HasValue
                            ? Enum.Parse<VariableMutability>(attr.Mutability.Value.ToString(), true)
                            : VariableMutability.Unknown;
                        variable.Constant = attr.Constant;
                        variable.Value = attr.Value;

                        if (rd.Component.Name == Ocpp201ComponentNames.Connector &&
                            rd.Variable.Name == "ConnectorType" &&
                            !string.IsNullOrWhiteSpace(attr.Value))
                        {
                            var connector = targetConnector ?? component.Connector;
                            if (connector is not null)
                            {
                                connector.ConnectorType = attr.Value;
                            }
                        }

                        if (rd.VariableCharacteristics is not null)
                        {
                            variable.Unit = rd.VariableCharacteristics.Unit;
                            variable.DataType = rd.VariableCharacteristics.DataType.ToString();
                            variable.MinLimit = rd.VariableCharacteristics.MinLimit;
                            variable.MaxLimit = rd.VariableCharacteristics.MaxLimit;
                            variable.ValuesList = rd.VariableCharacteristics.ValuesList;
                        }

                        component.ComponentVariables.Add(variable);
                    }
                }

                await UpdateComponent(component, shouldCreate);
            }

            try
            {
                await context.SaveChangesAsync();

                if (!tbc)
                {
                    // report's done - drop the sequence tracking so the id is free again.
                    // has to happen after the save, otherwise this seqNo is still only in the
                    // change tracker and would get written back out behind us.
                    await ClearRequest(requestId);
                    await context.SaveChangesAsync();
                    log.LogInformation("[{ci}]: Completed report id={ri} at seqNo={sn}", clientIdentifier, requestId, seqNumber);

                    var completedAtUtc = DateTimeOffset.UtcNow;
                    await EmitRegistrationCompletedAsync(clientIdentifier, chargingStation.AccountId, completedAtUtc);
                }
            }
            catch (Exception e)
            {
                log.LogError(e, "[{ci}]: Error while trying to save update for reqId={ri} seqNo={sn}",
                    clientIdentifier, requestId, seqNumber);
                return ReportNotificationIngestionResult.InternalError;
            }

            return ReportNotificationIngestionResult.Ok;
        }
        catch (AggregateRootNotFoundException)
        {
            log.LogError("[{ci}]: Request id={ri} was trying to update component info but no registered charging station was found",
                clientIdentifier, requestId);
            return ReportNotificationIngestionResult.InternalError;
        }
    }

    private async Task<bool> EnsureRequest(int requestId, int seqNumber)
    {
        var statuses = await context.Set<ReportBaseStatus>()
            .Where(s => s.RequestId == requestId)
            .ToListAsync();
        var set = statuses.Select(r => r.SeqNo)
            .ToImmutableSortedSet();

        if (!set.IsEmpty && (seqNumber <= set.Max || set.Contains(seqNumber)))
        {
            // yeah, we either have this or it's not valid
            return false;
        }

        await context.Set<ReportBaseStatus>().AddAsync(new ReportBaseStatus()
        {
            RequestId = requestId,
            SeqNo = seqNumber,
        });
        return true;
    }

    private async Task<List<int>> EnsurePieces(int requestId, int currentSeq)
    {
        var statuses = await context.Set<ReportBaseStatus>()
            .Where(s => s.RequestId == requestId)
            .ToListAsync();
        var set = statuses.Select(r => r.SeqNo).Append(currentSeq).ToImmutableSortedSet();
        return Enumerable.Range(0, set.Max)
            .Where(i => !set.Contains(i))
            .ToList();
    }

    private Task ClearRequest(int requestId)
    {
        return context.Set<ReportBaseStatus>()
            .Where(s => s.RequestId == requestId)
            .ExecuteDeleteAsync();
    }

    private async Task<ChargerComponent?> GetComponent(string clientIdentifier, string name, string? instance)
    {
        return await context.Set<ChargerComponent>()
            .FirstOrDefaultAsync(c =>
                c.ClientIdentifier == clientIdentifier &&
                c.ComponentName == name &&
                c.ComponentInstance == instance);
    }

    private async Task<ComponentVariable> GetOrCreateVariable(string clientIdentifier, string componentName,
        string variableName, string? componentInstance, string? variableInstance)
    {
        var entity = await context.Set<ComponentVariable>()
            .FirstOrDefaultAsync(v =>
                v.Component.ClientIdentifier == clientIdentifier &&
                v.Component.ComponentName == componentName &&
                v.Component.ComponentInstance == componentInstance &&
                v.Name == variableName &&
                v.Instance == variableInstance);
        if (entity is null)
        {
            entity = new ComponentVariable()
            {
                Name = variableName,
                Instance = variableInstance,
            };
        }

        return entity;
    }

    private async Task UpdateComponent(ChargerComponent component, bool shouldCreate)
    {
        if (shouldCreate)
        {
            await context.Set<ChargerComponent>().AddAsync(component);
        }
        else
        {
            context.Set<ChargerComponent>().Update(component);
        }
    }

    private async Task EmitRegistrationCompletedAsync(
        string clientIdentifier,
        Guid accountId,
        DateTimeOffset completedAtUtc)
    {
        try
        {
            var components = await context.Set<ChargerComponent>()
                .AsNoTracking()
                .Where(component =>
                    component.ClientIdentifier == clientIdentifier &&
                    component.ComponentName == "Connector" &&
                    component.Connector != null)
                .Include(component => component.Connector)
                .Include(component => component.ComponentVariables)
                .ToListAsync();

            var snapshot = new ChargerRegistrationSnapshot(
                clientIdentifier,
                accountId,
                components
                    .GroupBy(component => new
                    {
                        component.Connector!.EvseId,
                        component.Connector.ConnectorId,
                    })
                    .Select(group => new RegisteredConnectorSnapshot(
                        group.Key.EvseId,
                        group.Key.ConnectorId,
                        group.SelectMany(component =>
                                component.ComponentVariables ?? Enumerable.Empty<ComponentVariable>())
                            .Where(variable => variable.Name == "ConnectorType")
                            .Select(variable => variable.Value)
                            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))))
                    .ToArray(),
                completedAtUtc.UtcDateTime);

            await eventEmitter.TryEmitAsync(
                WebhookEventTypes.ChargerRegistrationCompleted,
                completedAtUtc,
                () => registrationEventMapper.Map(snapshot));
        }
        catch (Exception ex)
        {
            log.LogError(
                ex,
                "Could not publish registration completion event for charger {ci}.",
                clientIdentifier);
        }
    }
}
