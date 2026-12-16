using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models.Audit;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp201.v1.Services;

public sealed class CommandExecutionService(
    ILogger<CommandExecutionService> log,
    MedinillaOcppDbContext context) : ICommandExecutionService
{
    public async Task<IEnumerable<ExecutionResult>> FetchExecutionsForCharger(string clientIdentifier)
    {
        var executions = await context.Set<CommandExecution>()
            .Where(ce => ce.ChargingStationClientIdentifier == clientIdentifier)
            .ToListAsync();

        return executions
            .Select(e => new ExecutionResult(e.MessageId, e.ActionName, e.Error, e.ErrorMessage));
    }

    public async Task RegisterExecution(string clientIdentifier, string messageId, string actionName)
    {
        var execution = new CommandExecution()
        {
            ActionName = actionName,
            MessageId = messageId,
            Completed = false,
            Error = false,
            StartTime = DateTime.UtcNow,
            ChargingStationClientIdentifier = clientIdentifier,
        };
        await context.Set<CommandExecution>().AddAsync(execution);
        await context.SaveChangesAsync();

        log.LogInformation("[{ci}]: Registered execution id={ei} msgId={mi} action={an}",
            clientIdentifier,
            execution.Id,
            messageId,
            actionName);
    }

    public async Task SetExecutionResult(string clientIdentifier, ExecutionResult result)
    {
        var entity = await context.Set<CommandExecution>()
            .FirstOrDefaultAsync(ce => ce.MessageId == result.MessageId);
        if (entity is null)
        {
            log.LogError("[{ci}]: Could not find execution for msgId={mi}",
                clientIdentifier,
                result.MessageId);

            return;
        }

        entity.Error = result.Error;
        entity.ErrorMessage = result.ErrorMessage;
        entity.Completed = true;
        entity.EndTime = DateTime.UtcNow;

        await context.SaveChangesAsync();
    }
}
