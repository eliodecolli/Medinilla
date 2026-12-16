using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.InProcess.Tests.Contracts;

public class InMemoryCallStateStoreContractShould : CallStateStoreContract
{
    protected override Task<ICallStateStore?> CreateStoreAsync()
        => Task.FromResult<ICallStateStore?>(new InMemoryCallStateStore());

    protected override Task CleanupAsync(IReadOnlyCollection<string> chargerIds) => Task.CompletedTask;
}
