namespace Medinilla.Core.DataAccess.Relational.Enums;

public enum ConnectorStatus
{
    Available,
    Occupied,
    Preparing,
    Charging,
    SuspendedEVSE,
    SuspendedEV,
    Finishing,
    Reserved,
    Unavailable,
    Faulted,
}
