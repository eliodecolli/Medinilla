namespace Medinilla.Core.Abstractions.Transport;

public sealed record ChargerSession(string ChargerId, string ConnectionId, string Protocol, long ConnectedAtUnixMs);
