namespace Medinilla.Core.Services;

public interface ICommandExecutionService
{
    Task RegisterExecution(string clientIdentifier, string messageId, string actionName);

    Task SetExecutionResult(string clientIdentifier, ExecutionResult result);

    Task<IEnumerable<ExecutionResult>> FetchExecutionsForCharger(string clientIdentifier);
}
