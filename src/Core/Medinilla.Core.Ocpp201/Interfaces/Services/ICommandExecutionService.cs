using Medinilla.Core.Ocpp201.DataTypes.Core;
using Medinilla.Core.Abstractions.WAMP;
using System;
using System.Collections.Generic;
using System.Text;

namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface ICommandExecutionService
{
    Task RegisterExecution(string clientIdentifier, string messageId, string actionName);

    Task SetExecutionResult(string clientIdentifier, ExecutionResult result);

    Task<IEnumerable<ExecutionResult>> FetchExecutionsForCharger(string clientIdentifier);
}
