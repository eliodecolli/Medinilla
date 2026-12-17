using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Medinilla.Sequencing;

internal sealed class SequencingTimeoutSweeper : BackgroundService
{
    private readonly ConnectionSequencer _sequencer;
    private readonly OcppJSequencingOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SequencingTimeoutSweeper> _logger;

    public SequencingTimeoutSweeper(
        ConnectionSequencer sequencer,
        IOptions<OcppJSequencingOptions> options,
        TimeProvider timeProvider,
        ILogger<SequencingTimeoutSweeper> logger)
    {
        _sequencer = sequencer;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public Task SweepAsync(CancellationToken ct = default) => _sequencer.SweepAsync(ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.SweepInterval, _timeProvider);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await _sequencer.SweepAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "OCPP-J sequencing sweep failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
