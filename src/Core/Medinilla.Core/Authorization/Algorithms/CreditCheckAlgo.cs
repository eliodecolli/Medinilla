
namespace Medinilla.Core.Authorization;

public class CreditCheckAlgo : IAuthAlgorithm
{
    public int Priority => 1;

    public AuthorizationAlgorithm Algorithm => AuthorizationAlgorithm.CreditCheck;

    public Task<TokenAuthorizationStatus> Authorize(AuthorizationContext context)
    {
        var status = TokenAuthorizationStatus.Accepted;
        var details = AuthDetailsBlob.Read(context.AuthorizationDetails.AuthBlob);

        if (context.IdToken is not null &&
            details is not null &&
            details.CreditCheck is not null &&
            details.CreditCheck.Flag)
        {
            status = (context.IdToken.User.ActiveCredit ?? -1.0M) >= (context.UserActiveCredit ?? 0.0M) ?
                TokenAuthorizationStatus.Accepted :
                TokenAuthorizationStatus.NoCredit;

            return Task.FromResult(status);
        }

        return Task.FromResult(status);
    }
}
