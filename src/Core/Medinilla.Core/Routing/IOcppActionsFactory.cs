namespace Medinilla.Core.Routing;

public interface IOcppActionsFactory
{
    IOcppAction? GetAction(string actionName);
}
