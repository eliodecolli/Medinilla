using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class AuthorizeResponse
{
    public required IdTagInfo IdTagInfo { get; init; }
}
