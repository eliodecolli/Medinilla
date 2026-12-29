namespace Medinilla.Core.Authorization;

public interface IAuthAlgorithm
{
    int Priority { get; }

    AuthorizationAlgorithm Algorithm { get; }

    Task<TokenAuthorizationStatus> Authorize(AuthorizationContext context);
}
