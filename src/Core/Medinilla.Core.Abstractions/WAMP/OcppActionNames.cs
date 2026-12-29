namespace Medinilla.Core.Abstractions.WAMP;

public static class OcppActionNames
{
    public const string Authorize = "Authorize";
    
    public const string BootNotification = "BootNotification";
    
    public const string Heartbeat = "Heartbeat";

    public const string DataTransfer = "DataTransfer";

    public const string SecurityEventNotification = "SecurityEventNotification";

    public const string StatusNotification = "StatusNotification";

    public const string StartTransaction = "StartTransaction";

    public const string MeterValues = "MeterValues";

    public const string StopTransaction = "StopTransaction";

    public const string TransactionEvent = "TransactionEvent";

    public const string SetVariables = "SetVariables";

    public const string GetVariables = "GetVariables";

    public const string GetBaseReport = "GetBaseReport";

    public const string Reset = "Reset";

    public const string NotifyReport = "NotifyReport";

    public const string RequestStartTransaction = "RequestStartTransaction";

    public const string RequestStopTransaction = "RequestStopTransaction";

    public const string RemoteStartTransaction = "RemoteStartTransaction";

    public const string RemoteStopTransaction = "RemoteStopTransaction";

    public const string GetConfiguration = "GetConfiguration";

    public const string ChangeConfiguration = "ChangeConfiguration";

    public const string UnlockConnector = "UnlockConnector";

    public const string ChangeAvailability = "ChangeAvailability";

    public const string ClearCache = "ClearCache";
}
