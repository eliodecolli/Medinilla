using Medinilla.Core.Interfaces.Sequencing;

namespace Medinilla.Core.v1;

public class OcppCallTimeoutSweeper : IOcppCallTimeoutSweeper
{
    public Task SweepAsync(CancellationToken ct = default) => throw new NotImplementedException();
}
