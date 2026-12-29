namespace Medinilla.Core.DataAccess.Relational.Enums;

public enum ReadingContext
{
    InterruptionBegin,
    InterruptionEnd,
    Other,
    SampleClock,
    SamplePeriodic,
    TransactionBegin,
    TransactionEnd,
    Trigger,
}
