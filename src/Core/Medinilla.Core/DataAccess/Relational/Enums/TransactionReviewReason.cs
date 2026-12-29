namespace Medinilla.Core.DataAccess.Relational.Enums;

public enum TransactionReviewReason
{
    ConflictingStop,
    MeterWentBackwards,
    PossibleMissedStop,
    StopWithoutId,
    SupersededByNewStart,
    UnknownTransactionId,
}
