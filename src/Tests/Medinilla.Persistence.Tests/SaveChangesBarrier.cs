using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Medinilla.Persistence.Tests;

internal sealed class SaveChangesBarrier : SaveChangesInterceptor
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly TaskCompletionSource _released =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _remaining;

    public SaveChangesBarrier(int participants)
    {
        _remaining = participants;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        var remaining = Interlocked.Decrement(ref _remaining);
        if (remaining == 0)
        {
            _released.TrySetResult();
        }

        if (remaining >= 0)
        {
            await _released.Task.WaitAsync(Timeout, cancellationToken);
        }

        return result;
    }
}
