using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.Logic.Authorization;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp201.Logic.Authorization;

public sealed class AuthorizationAlgorithmFactory
{
    private Dictionary<AuthorizationAlgorithm, IAuthAlgorithm> _store;
    private ILogger<AuthorizationAlgorithmFactory> logger;

    public AuthorizationAlgorithmFactory(IEnumerable<IAuthAlgorithm> algorithms,
        ILogger<AuthorizationAlgorithmFactory> logger)
    {
        this.logger = logger;
        _store = new Dictionary<AuthorizationAlgorithm, IAuthAlgorithm>();
        foreach (var algorithm in algorithms)
        {
            _store.Add(algorithm.Algorithm, algorithm);
        }
    }

    public IAuthAlgorithm? Get(AuthorizationAlgorithm algorithm) => _store[algorithm] ?? null;

    public IAuthAlgorithm[] All() => [.. _store.Values.OrderBy(a => a.Priority)];

    public async Task<string> RunAuthorization(AuthorizationContext context)
    {
        var status = AuthorizeStatus.Accepted;

        foreach (var algorithm in All())
        {
            status = await algorithm.Authorize(context);
            if (status != AuthorizeStatus.Accepted)
            {
                logger.LogError($"Running Authorization: {Enum.GetName(algorithm.Algorithm)}: FAIL");
                break;
            }
        }

        return status;
    }
}