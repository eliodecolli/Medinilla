using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Services;

public sealed class DatabaseChargerCredentialSource(
    MedinillaOcppDbContext context,
    ILogger<DatabaseChargerCredentialSource> log) : IChargerCredentialSource
{
    public async Task<ChargerCredentialLookupResult> GetAsync(
        string chargerId,
        bool refresh,
        CancellationToken ct = default)
    {
        _ = refresh;

        try
        {
            var row = await (
                from credential in context.Set<ChargerCredential>()
                join station in context.Set<ChargingStation>()
                    on credential.ChargingStationId equals station.Id
                where station.ClientIdentifier == chargerId
                select new
                {
                    credential.Version,
                    credential.KeyVersion,
                    credential.Revoked,
                    credential.Salt,
                    credential.Hash,
                    credential.Iterations,
                    credential.PendingKeyVersion,
                    credential.PendingSalt,
                    credential.PendingHash,
                    credential.PendingIterations,
                }).FirstOrDefaultAsync(ct);

            if (row is null)
            {
                return ChargerCredentialLookupResult.Unknown;
            }

            return ChargerCredentialLookupResult.Found(
                new ChargerCredentialRecord(
                    row.Version,
                    row.Revoked,
                    row.Salt,
                    row.Hash,
                    row.Iterations,
                    row.KeyVersion > 0 ? row.KeyVersion : row.Version,
                    row.PendingKeyVersion,
                    row.PendingSalt,
                    row.PendingHash,
                    row.PendingIterations));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not read the credential for {ChargerId}.", chargerId);
            return ChargerCredentialLookupResult.Unavailable;
        }
    }
}
