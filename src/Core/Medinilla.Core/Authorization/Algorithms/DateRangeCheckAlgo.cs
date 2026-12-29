
namespace Medinilla.Core.Authorization;

public class DateRangeCheckAlgo : IAuthAlgorithm
{
    public int Priority => 1;

    public AuthorizationAlgorithm Algorithm => AuthorizationAlgorithm.DateRangeCheck;

    public Task<TokenAuthorizationStatus> Authorize(AuthorizationContext context)
    {
        var status = TokenAuthorizationStatus.Accepted;

        var details = AuthDetailsBlob.Read(context.AuthorizationDetails.AuthBlob);

        if (details is not null &&
            details.DateRangeCheck is not null)
        {
            var now = DateTime.UtcNow;
            status = now > details.DateRangeCheck.Start && now < details.DateRangeCheck.End ?
                TokenAuthorizationStatus.Accepted :
                TokenAuthorizationStatus.NotAtThisTime;
        }

        return Task.FromResult(status);
    }
}