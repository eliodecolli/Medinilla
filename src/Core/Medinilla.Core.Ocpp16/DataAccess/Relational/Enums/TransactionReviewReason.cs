namespace Medinilla.Core.Ocpp16.DataAccess.Relational.Enums;

public enum TransactionReviewReason
{
    ConflictingStop,
    MeterWentBackwards,
    StopWithoutId,
    SupersededByNewStart,
    UnknownTransactionId,
}
