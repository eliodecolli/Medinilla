namespace Medinilla.Core.Ocpp201.DataTypes.Core;

public sealed record ExecutionOutcome(bool Failed, string? Info)
{
    public static ExecutionOutcome Unreadable { get; } = new(true, "Incoming charger response could not be serialized.");
}
