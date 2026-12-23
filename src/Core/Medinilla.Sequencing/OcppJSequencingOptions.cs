namespace Medinilla.Sequencing;

public sealed class OcppJSequencingOptions
{
    public int InboundQueueLimit { get; set; } = 3;

    public TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(90);

    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(5);
}
