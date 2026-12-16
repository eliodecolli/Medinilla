using Medinilla.Core.Ocpp201.Logic.Authorization;

namespace Medinilla.Core.Ocpp201.Interfaces;

public interface IAuthAlgorithm
{
    int Priority { get; }

    AuthorizationAlgorithm Algorithm { get; }

    Task<string> Authorize(AuthorizationContext context);
}