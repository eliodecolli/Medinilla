namespace Medinilla.Core.Services;

public interface IChargerOperations
{
    Task StartAsync(ChargerStartRequest request);

    Task StopAsync(ChargerStopRequest request);

    Task ResetAsync(ChargerResetRequest request);
}
