using Medinilla.Core.DataAccess.Relational.Enums;

namespace Medinilla.Core.Services;

public sealed record IssuedToken(string Token, IdTokenType Type, DateTime ExpiryDate);
