using Microsoft.EntityFrameworkCore;

namespace Medinilla.Core.DataAccess.Relational;

public sealed class ConflictRetry(MedinillaOcppDbContext context)
{
    public const int MaxAttempts = 5;

    public async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var result = await work();
                await context.SaveChangesAsync(cancellationToken);
                return result;
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                context.ChangeTracker.Clear();
            }
            catch (DbUpdateException ex) when (attempt < MaxAttempts && DatabaseErrors.IsUniqueViolation(ex))
            {
                context.ChangeTracker.Clear();
            }
        }
    }
}
