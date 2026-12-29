
namespace Medinilla.Core.Authorization;

public sealed class EvseCheckAlgo : IAuthAlgorithm
{
    public AuthorizationAlgorithm Algorithm => AuthorizationAlgorithm.EvseCheck;

    public int Priority => 1;

    public Task<TokenAuthorizationStatus> Authorize(AuthorizationContext context)
    {
        var status = TokenAuthorizationStatus.Accepted;

        var authDetails = context.AuthorizationDetails;
        if (authDetails.AuthBlob is null)
        {
            throw new OcppAuthorizationException("Authorization Details Blob was not set.");
        }

        var data = AuthDetailsBlob.Read(authDetails.AuthBlob);

        if (data is not null &&
            data.EvseCheck is not null &&
            context.EvseId is not null)
        {
            var evseId = context.EvseId;
            status = data.EvseCheck.Evses.Any(e => e.EvseId == evseId && e.Allowed) ?
                TokenAuthorizationStatus.Accepted :
                TokenAuthorizationStatus.NotAllowedTypeEVSE;
        }

        return Task.FromResult(status);
    }
}
