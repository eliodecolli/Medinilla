using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.Logic.Authorization;
using System.Text.Json;

namespace Medinilla.Core.Ocpp201.Logic.Authorization.Algorithms;

public class DateRangeCheckAlgo : IAuthAlgorithm
{
    public int Priority => 1;

    public AuthorizationAlgorithm Algorithm => AuthorizationAlgorithm.DateRangeCheck;

    public Task<string> Authorize(AuthorizationContext context)
    {
        var status = AuthorizeStatus.Accepted;

        var details = context.AuthorizationDetails.AuthBlob.Deserialize<AuthDetailsBlob>();

        if (details is not null &&
            details.DateRangeCheck is not null)
        {
            var now = DateTime.UtcNow;
            status = now > details.DateRangeCheck.Start && now < details.DateRangeCheck.End ?
                AuthorizeStatus.Accepted :
                AuthorizeStatus.NotAtThisTime;
        }

        return Task.FromResult(status);
    }
}