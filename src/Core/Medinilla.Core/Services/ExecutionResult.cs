namespace Medinilla.Core.Services;

public sealed record ExecutionResult(string MessageId, string ActionName, bool Error, string? ErrorMessage, bool Completed = false);
