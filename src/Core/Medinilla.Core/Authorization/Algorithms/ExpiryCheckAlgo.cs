
namespace Medinilla.Core.Authorization;

public sealed class ExpiryCheckAlgo : IAuthAlgorithm
{
    public AuthorizationAlgorithm Algorithm => AuthorizationAlgorithm.ExpirationCheck;

    public int Priority => 1;

    public Task<TokenAuthorizationStatus> Authorize(AuthorizationContext context)
    {
        var status = TokenAuthorizationStatus.Accepted;

        if (context.IdToken is not null)
        {
            status = DateTime.UtcNow > context.IdToken.ExpiryDate ?
            TokenAuthorizationStatus.Expired :
            TokenAuthorizationStatus.Accepted;
        }

        return Task.FromResult(status);
    }
}