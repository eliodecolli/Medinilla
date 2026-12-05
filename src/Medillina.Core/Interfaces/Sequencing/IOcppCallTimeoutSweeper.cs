namespace Medinilla.Core.Interfaces.Sequencing;

public interface IOcppCallTimeoutSweeper
{
    Task SweepAsync(CancellationToken ct = default);
}
