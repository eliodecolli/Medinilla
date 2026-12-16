namespace Medinilla.Core.Ocpp201.Commands;

public interface IOcppChargerCommandFactory
{
    IOcppChargerCommand? GetCommand(string action);
}
