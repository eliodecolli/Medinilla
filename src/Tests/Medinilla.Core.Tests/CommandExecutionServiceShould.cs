using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models.Audit;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Medinilla.Core.Tests;

public class CommandExecutionServiceShould : IDisposable
{
    private const string ClientIdentifier = "station-1";
    private readonly TestDbContext _context;

    public CommandExecutionServiceShould()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestDbContext(options);
    }

    [Fact]
    public async Task FetchExecutionsForChargerReturnsTheirCorrelationIdAndCompletedState()
    {
        var startTime = new DateTime(2026, 1, 2, 15, 0, 0, DateTimeKind.Utc);
        _context.Set<CommandExecution>().AddRange(
            new CommandExecution
            {
                ChargingStationClientIdentifier = ClientIdentifier,
                MessageId = "msg-completed",
                ActionName = "Reset",
                StartTime = startTime,
                Completed = true,
                Error = false,
                ErrorMessage = "Accepted",
            },
            new CommandExecution
            {
                ChargingStationClientIdentifier = ClientIdentifier,
                MessageId = "msg-pending",
                ActionName = "GetVariables",
                StartTime = startTime,
                Completed = false,
                Error = false,
            });
        await _context.SaveChangesAsync();
        var service = new CommandExecutionService(
            NullLogger<CommandExecutionService>.Instance,
            _context);

        var result = (await service.FetchExecutionsForCharger(ClientIdentifier)).ToList();

        var completed = Assert.Single(result, execution => execution.MessageId == "msg-completed");
        Assert.True(completed.Completed);
        Assert.Equal("Accepted", completed.ErrorMessage);
        var pending = Assert.Single(result, execution => execution.MessageId == "msg-pending");
        Assert.False(pending.Completed);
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
}
