namespace Medinilla.Core.Services;

public sealed record ExecutionOutcome(bool Failed, string? Info)
{
    public static ExecutionOutcome Unreadable { get; } = new(true, "Incoming charger response could not be serialized.");
}
