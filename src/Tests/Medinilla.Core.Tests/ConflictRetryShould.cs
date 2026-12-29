using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Medinilla.Core.Tests;

public class ConflictRetryShould
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveOnceAfterAConflictAndClearTheTrackerBeforeRetrying(bool uniqueViolation)
    {
        var options = Options();
        using var context = new FailOnceDbContext(options, () => uniqueViolation
            ? new DbUpdateException(
                "Simulated unique violation",
                new PostgresException("duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation))
            : new DbUpdateConcurrencyException("Simulated concurrency conflict"));
        var retry = new ConflictRetry(context);
        var attempts = 0;

        var result = await retry.RunAsync(async () =>
        {
            attempts++;
            await Task.Yield();
            context.Add(new Account { Id = Guid.NewGuid(), Name = $"attempt-{attempts}" });
            return attempts;
        });

        Assert.Equal(2, result);
        Assert.Equal(2, attempts);
        Assert.Equal(2, context.SaveAttempts);
        var stored = await context.Set<Account>().AsNoTracking().SingleAsync();
        Assert.Equal("attempt-2", stored.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GiveUpAfterTheAttemptLimitAndPropagateTheConflict(bool uniqueViolation)
    {
        var options = Options();
        using var context = new AlwaysFailingDbContext(options, () => uniqueViolation
            ? new DbUpdateException(
                "Simulated unique violation",
                new PostgresException("duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation))
            : new DbUpdateConcurrencyException("Simulated concurrency conflict"));
        var retry = new ConflictRetry(context);
        var attempts = 0;

        var error = await Record.ExceptionAsync(async () =>
        {
            await retry.RunAsync(async () =>
            {
                attempts++;
                await Task.Yield();
                context.Add(new Account { Id = Guid.NewGuid(), Name = $"attempt-{attempts}" });
                return attempts;
            });
        });

        Assert.Equal(ConflictRetry.MaxAttempts, attempts);
        Assert.Equal(ConflictRetry.MaxAttempts, context.SaveAttempts);
        if (uniqueViolation)
        {
            Assert.IsType<DbUpdateException>(error);
        }
        else
        {
            Assert.IsType<DbUpdateConcurrencyException>(error);
        }
    }

    [Fact]
    public async Task DoNotRetryAnUnrelatedUpdateFailure()
    {
        var options = Options();
        var expected = new DbUpdateException("Simulated failure", new InvalidOperationException("Not a conflict"));
        using var context = new AlwaysFailingDbContext(options, () => expected);
        var retry = new ConflictRetry(context);
        var attempts = 0;

        var actual = await Assert.ThrowsAsync<DbUpdateException>(() => retry.RunAsync(async () =>
        {
            attempts++;
            await Task.Yield();
            context.Add(new Account { Id = Guid.NewGuid(), Name = "attempt" });
            return attempts;
        }));

        Assert.Same(expected, actual);
        Assert.Equal(1, attempts);
        Assert.Equal(1, context.SaveAttempts);
    }

    private static DbContextOptions<MedinillaOcppDbContext> Options() =>
        new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

    private class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }

    private sealed class FailOnceDbContext(
        DbContextOptions<MedinillaOcppDbContext> options,
        Func<Exception> failure) : TestDbContext(options)
    {
        public int SaveAttempts { get; private set; }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveAttempts++;
            if (SaveAttempts == 1)
            {
                throw failure();
            }

            return base.SaveChangesAsync(cancellationToken);
        }
    }

    private sealed class AlwaysFailingDbContext(
        DbContextOptions<MedinillaOcppDbContext> options,
        Func<Exception> failure) : TestDbContext(options)
    {
        public int SaveAttempts { get; private set; }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveAttempts++;
            throw failure();
        }
    }
}
