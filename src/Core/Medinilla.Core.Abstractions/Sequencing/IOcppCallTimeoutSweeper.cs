namespace Medinilla.Core.Abstractions.Sequencing;

public interface IOcppCallTimeoutSweeper
{
    Task SweepAsync(CancellationToken ct = default);
}
