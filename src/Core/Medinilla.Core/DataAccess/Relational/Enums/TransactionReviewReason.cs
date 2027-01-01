namespace Medinilla.Core.DataAccess.Relational.Enums;

public enum TransactionReviewReason
{
    ConflictingStop,
    MeterWentBackwards,
    StopWithoutId,
    SupersededByNewStart,
    UnknownTransactionId,
}
