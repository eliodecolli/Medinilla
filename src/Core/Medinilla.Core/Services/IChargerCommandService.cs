namespace Medinilla.Core.Services;

public interface IChargerCommandService
{
    Task<ChargerStartResult> StartAsync(ChargerStartCommand command);

    Task StopAsync(ChargerStopRequest request);

    Task ResetAsync(ChargerResetRequest request);
}
