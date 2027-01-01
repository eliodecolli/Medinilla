namespace Medinilla.Core.Ocpp16.DataAccess.Relational.Enums;

public enum TransactionStopReason
{
    DeAuthorized,
    EmergencyStop,
    EnergyLimitReached,
    EVDisconnected,
    GroundFault,
    HardReset,
    ImmediateReset,
    Local,
    LocalOutOfCredit,
    MasterPass,
    Other,
    OvercurrentFault,
    PowerLoss,
    PowerQuality,
    Reboot,
    Remote,
    SOCLimitReached,
    SoftReset,
    StoppedByEV,
    TimeLimitReached,
    Timeout,
    UnlockCommand,
}
