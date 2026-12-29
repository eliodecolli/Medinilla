
namespace Medinilla.Core.Authorization;

public class DefaultAuthorization : IAuthAlgorithm
{
    public AuthorizationAlgorithm Algorithm => AuthorizationAlgorithm.Default;

    public int Priority => 0;

    public Task<TokenAuthorizationStatus> Authorize(AuthorizationContext context)
    {
        // The action layer is responsible for resolving the IdToken (DB lookup
        // for a request-supplied token, or recovery from a previous event) and
        // placing it on the context before invoking the pipeline. We don't
        // query the DB here.
        var idToken = context.IdToken;

        if (idToken is null)
        {
            return Task.FromResult(
                context.SkipIfNullToken ? TokenAuthorizationStatus.Accepted : TokenAuthorizationStatus.Invalid);
        }

        if (idToken.Blocked)
        {
            return Task.FromResult(TokenAuthorizationStatus.Blocked);
        }

        return Task.FromResult(TokenAuthorizationStatus.Accepted);
    }
}