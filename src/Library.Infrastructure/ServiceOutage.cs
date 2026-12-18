using System.Net;
using Npgsql;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Library.Infrastructure;

/// <summary>A service the run depends on stopped answering, so every further book would fail for the same reason.</summary>
public sealed class ServiceUnavailableException(string service, Exception inner)
    : Exception($"{service} is not available: {inner.Message}", inner);

public static class ServiceOutage
{
    public const string Database = "the database";
    public const string ModelServer = "the embedding server";

    /// <summary>One sentence about a lost service; null when the error is none.</summary>
    public static string? Describe(Exception exception, CancellationToken cancellationToken) =>
        exception is ServiceUnavailableException ? exception.Message
        : Identify(exception, cancellationToken) is { } service ? $"{service} is not available: {exception.Message}"
        : null;

    /// <summary>Names the service behind a lost connection; null when the error belongs to the book being processed or to a cancelled run.</summary>
    public static string? Identify(Exception exception, CancellationToken cancellationToken)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            switch (ex)
            {
                // Class 57P: the server is shutting down or starting up. Any other server-side error answers the statement that was sent.
                case PostgresException postgres:
                    return postgres.SqlState.StartsWith("57P", StringComparison.Ordinal) ? Database : null;
                case NpgsqlException:
                    return Database;
                case HttpRequestException { StatusCode: null or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout }:
                case TimeoutRejectedException or BrokenCircuitException:
                case TaskCanceledException when !cancellationToken.IsCancellationRequested:
                    return ModelServer;
            }
        }

        return null;
    }
}
