namespace Medinilla.Core.Services;

public interface IChargerOperations
{
    void CheckStart(ChargerStartCommand command);

    Task StartAsync(ChargerStartRequest request);

    Task StopAsync(ChargerStopRequest request);

    Task ResetAsync(ChargerResetRequest request);
}
