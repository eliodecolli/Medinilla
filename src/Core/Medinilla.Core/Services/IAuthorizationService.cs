using Medinilla.Core.Authorization;

namespace Medinilla.Core.Services;

public enum AuthorizationProcessingStatus
{
    Completed,
    ChargingStationNotFound,
    AuthorizationError,
}

public sealed record AuthorizationDecision(
    AuthorizationProcessingStatus Status,
    TokenAuthorizationStatus? TokenStatus = null,
    DateTime? CacheExpiryDateTime = null,
    string? ErrorMessage = null)
{
    public static AuthorizationDecision Completed(
        TokenAuthorizationStatus status,
        DateTime? cacheExpiryDateTime = null) =>
        new(AuthorizationProcessingStatus.Completed, status, cacheExpiryDateTime);

    public static AuthorizationDecision ChargingStationNotFound() =>
        new(AuthorizationProcessingStatus.ChargingStationNotFound);

    public static AuthorizationDecision AuthorizationError(string message) =>
        new(AuthorizationProcessingStatus.AuthorizationError, ErrorMessage: message);
}

public interface IAuthorizationService
{
    Task<AuthorizationDecision> ProcessAuthorization(string clientIdentifier, string? token);
}
