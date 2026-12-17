using Microsoft.Extensions.Logging;

namespace Screening.Application.UnitTests;

/// <summary>Keeps every formatted log message (and the values of its properties), so tests can check what was logged.</summary>
public sealed class ListLogger<T> : ILogger<T>
{
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Messages => _messages;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);

        var values = state is IEnumerable<KeyValuePair<string, object?>> properties
            ? string.Join(" ", properties.Select(property => $"{property.Key}={property.Value}"))
            : string.Empty;
        _messages.Add($"{formatter(state, exception)} | {values}");
    }
}
