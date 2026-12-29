using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;

namespace Medinilla.Core.Ocpp201.DataAccess.Relational.Models.Authorization;

public class IdToken
{
    private string _token = string.Empty;

    public Guid Id { get; set; }

    public Guid ChargingStationId { get; set; }

    public Guid AuthorizationUserId { get; set; }

    public string Token
    {
        get => _token;
        set
        {
            _token = value;
            NormalizedToken = NormalizeToken(value);
        }
    }

    public string NormalizedToken { get; private set; } = string.Empty;

    public IdTokenType IdType { get; set; }

    public DateTime? CreatedDate { get; set; }

    public DateTime? ExpiryDate { get; set; }

    public bool Blocked { get; set; }

    public virtual ChargingStation ChargingStation { get; set; }

    public virtual AuthorizationUser User { get; set; }

    public static string NormalizeToken(string token) => token.Trim().ToUpperInvariant();
}

public static class IdTokenLookup
{
    public static IdToken? FindByToken(this IEnumerable<IdToken> tokens, string token)
    {
        var normalized = IdToken.NormalizeToken(token);
        return tokens.FirstOrDefault(t => t.NormalizedToken == normalized);
    }
}
