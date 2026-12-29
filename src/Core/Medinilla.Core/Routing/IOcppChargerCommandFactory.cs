namespace Medinilla.Core.Routing;

public interface IOcppChargerCommandFactory
{
    IOcppChargerCommand? GetCommand(string action);
}
