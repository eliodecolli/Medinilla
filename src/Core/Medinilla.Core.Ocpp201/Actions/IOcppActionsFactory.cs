namespace Medinilla.Core.Ocpp201.Actions;

public interface IOcppActionsFactory
{
    IOcppAction? GetAction(string actionName);
}