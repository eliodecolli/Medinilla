namespace Medinilla.Core.Exceptions;

public sealed class AccountNotFoundException(Guid accountId)
    : Exception($"Account not found: {accountId:D}")
{
    public Guid AccountId { get; } = accountId;
}
