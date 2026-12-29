using Medinilla.Adapters.Grpc.Contracts.Provisioning;
using Medinilla.Simulator.Tests.Fixture;
using Medinilla.Simulator.Tests.Ocpp201;

namespace Medinilla.Simulator.Tests.Scenarios;

public class AllowAnonymousSimulatorShould : IAsyncLifetime
{
    private const string ChargerId = "station-anonymous";
    private const string AccountName = "AutoAccount";

    private SimulatorHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await SimulatorHost.StartAsync(
            allowAnonymous: true,
            autoRegisterAccountName: AccountName);
        await _host.ProvisioningClient.CreateAccountAsync(new CreateAccountRequest
        {
            Name = AccountName,
        });
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task LetAnUnprovisionedChargerAutoRegisterWithoutCredentials()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, password: null);

        var boot = await charger.BootAsync();

        Assert.Equal(3, boot[0].GetInt32());
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());
    }
}
