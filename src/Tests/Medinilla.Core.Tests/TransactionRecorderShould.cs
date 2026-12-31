using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Tests;

public class TransactionRecorderShould : IDisposable
{
    private static readonly DateTime Timestamp = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly TestDbContext _context;
    private readonly RecordingLogger _logger = new();
    private readonly TransactionRecorder _recorder;
    private readonly Guid _stationId = Guid.NewGuid();

    public TransactionRecorderShould()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestDbContext(options);
        _recorder = new TransactionRecorder(_context, _logger);
    }

    [Fact]
    public async Task KeepTheFirstStopWhenPreserveExistingStopIsRequested()
    {
        var transactionId = await StartTransaction();
        var firstEnd = Timestamp.AddMinutes(10);
        await _recorder.StopAsync(new TransactionStopped(
            _stationId,
            transactionId,
            null,
            null,
            null,
            null,
            firstEnd,
            150m,
            50m,
            TransactionStopReason.Local,
            "Local",
            "stop-token",
            null,
            true,
            null));
        await _context.SaveChangesAsync();

        var outcome = await _recorder.StopAsync(new TransactionStopped(
            _stationId,
            transactionId,
            null,
            null,
            null,
            null,
            firstEnd.AddMinutes(5),
            170m,
            70m,
            TransactionStopReason.Remote,
            "Remote",
            "other-token",
            null,
            false,
            TransactionReviewReason.ConflictingStop,
            PreserveExistingStop: true));
        await _context.SaveChangesAsync();

        Assert.False(outcome.WasNewlyEnded);
        var stored = await _context.Set<Transaction>().AsNoTracking().SingleAsync();
        Assert.Equal(firstEnd, stored.EndedAt);
        Assert.Equal(150m, stored.MeterStopWh);
        Assert.Equal(50m, stored.EnergyWh);
        Assert.Equal(TransactionStopReason.Local, stored.StopReason);
        Assert.Equal("Local", stored.RawStopReason);
        Assert.Equal("stop-token", stored.StopToken);
        Assert.Equal(TransactionReviewReason.ConflictingStop, stored.ReviewReason);
    }

    [Fact]
    public async Task OverwriteTheExistingStopByDefault()
    {
        var transactionId = await StartTransaction();
        var firstEnd = Timestamp.AddMinutes(10);
        await _recorder.StopAsync(new TransactionStopped(
            _stationId,
            transactionId,
            null,
            null,
            null,
            null,
            firstEnd,
            150m,
            50m,
            TransactionStopReason.Local,
            "Local",
            "stop-token",
            null,
            true,
            null));
        await _context.SaveChangesAsync();

        var outcome = await _recorder.StopAsync(new TransactionStopped(
            _stationId,
            transactionId,
            null,
            null,
            null,
            null,
            firstEnd.AddMinutes(5),
            170m,
            70m,
            TransactionStopReason.Remote,
            "Remote",
            "other-token",
            null,
            true,
            null));
        await _context.SaveChangesAsync();

        Assert.False(outcome.WasNewlyEnded);
        var stored = await _context.Set<Transaction>().AsNoTracking().SingleAsync();
        Assert.Equal(firstEnd.AddMinutes(5), stored.EndedAt);
        Assert.Equal(170m, stored.MeterStopWh);
        Assert.Equal(70m, stored.EnergyWh);
        Assert.Equal(TransactionStopReason.Remote, stored.StopReason);
        Assert.Equal("Remote", stored.RawStopReason);
        Assert.Equal("other-token", stored.StopToken);
    }

    private async Task<Guid> StartTransaction()
    {
        var outcome = await _recorder.StartAsync(new TransactionStarted(
            _stationId,
            "ocpp2.0.1",
            "wire-1",
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null));
        await _context.SaveChangesAsync();
        return outcome.Transaction.Id;
    }

    public void Dispose() => _context.Dispose();

    private sealed class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }

    private sealed class RecordingLogger : ILogger<TransactionRecorder>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
