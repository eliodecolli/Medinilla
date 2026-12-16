namespace Medinilla.Core.Ocpp201.Logic.Authorization;

public enum AuthorizationAlgorithm
{
    Default,
    ExpirationCheck,
    EvseCheck,
    LocationCheck,
    DateRangeCheck,
    CreditCheck
}
