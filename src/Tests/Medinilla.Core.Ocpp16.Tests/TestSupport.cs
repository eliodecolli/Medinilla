using Google.Protobuf;
using Medinilla.Core.Events;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Tests;

internal sealed class FakeApplicationEventEmitter : IApplicationEventEmitter
{
    public List<EmittedEvent> Events { get; } = [];

    public Task TryEmitAsync<TPayload>(
        string eventType,
        DateTimeOffset completedAtUtc,
        Func<TPayload> buildPayload,
        CancellationToken cancellationToken = default)
        where TPayload : IMessage<TPayload>
    {
        Events.Add(new EmittedEvent(eventType, completedAtUtc, buildPayload()));
        return Task.CompletedTask;
    }

    internal sealed record EmittedEvent(
        string EventType,
        DateTimeOffset CompletedAtUtc,
        object Payload);
}

internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Entries.Add((logLevel, formatter(state, exception)));
    }
}
