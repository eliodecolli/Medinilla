namespace Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

public class Component
{
    public EVSE? Evse { get; set; }

    public string Name { get; set; }

    public string? Instance { get; set; }
}
