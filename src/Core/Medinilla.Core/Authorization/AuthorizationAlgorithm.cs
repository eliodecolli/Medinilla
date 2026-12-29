namespace Medinilla.Core.Authorization;

public enum AuthorizationAlgorithm
{
    Default,
    ExpirationCheck,
    EvseCheck,
    LocationCheck,
    DateRangeCheck,
    CreditCheck
}
