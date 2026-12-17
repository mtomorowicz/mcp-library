using System.Net;
using Npgsql;

namespace Library.Infrastructure.Tests;

public sealed class ServiceOutageTests
{
    private static readonly CancellationToken Cancelled = new(canceled: true);

    [Fact]
    public void Lost_connections_and_timeouts_are_outages()
    {
        Identify(new NpgsqlException("connection refused")).ShouldBe(ServiceOutage.Database);
        Identify(new InvalidOperationException("wrapped", new NpgsqlException("gone"))).ShouldBe(ServiceOutage.Database);
        Identify(new PostgresException("shutting down", "FATAL", "FATAL", "57P01")).ShouldBe(ServiceOutage.Database);
        Identify(new HttpRequestException("refused")).ShouldBe(ServiceOutage.ModelServer);
        Identify(new HttpRequestException("busy", null, HttpStatusCode.ServiceUnavailable)).ShouldBe(ServiceOutage.ModelServer);
        Identify(new TaskCanceledException("HttpClient.Timeout")).ShouldBe(ServiceOutage.ModelServer);
    }

    [Fact]
    public void Errors_about_one_book_and_a_cancelled_run_are_not()
    {
        Identify(new PostgresException("duplicate key", "ERROR", "ERROR", "23505")).ShouldBeNull();
        Identify(new HttpRequestException("too long", null, HttpStatusCode.RequestEntityTooLarge)).ShouldBeNull();
        Identify(new FileNotFoundException("01.md")).ShouldBeNull();
        ServiceOutage.Identify(new TaskCanceledException(), Cancelled).ShouldBeNull();
    }

    private static string? Identify(Exception exception) => ServiceOutage.Identify(exception, CancellationToken.None);
}
