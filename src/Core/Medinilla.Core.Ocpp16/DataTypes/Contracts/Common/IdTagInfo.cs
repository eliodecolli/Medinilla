namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

public sealed class IdTagInfo
{
    public required AuthorizeStatusEnum Status { get; init; }

    public DateTime? ExpiryDate { get; init; }

    public string? ParentIdTag { get; init; }
}
