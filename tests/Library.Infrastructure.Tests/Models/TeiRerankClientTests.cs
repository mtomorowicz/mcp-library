using System.Net;
using System.Text.Json;
using Library.Infrastructure.Models;

namespace Library.Infrastructure.Tests.Models;

public sealed class TeiRerankClientTests
{
    [Fact]
    public async Task Posts_query_and_texts_to_rerank_and_returns_scores_sorted_descending()
    {
        string? requestBody = null;
        var handler = new StubHandler(request =>
        {
            request.RequestUri!.AbsolutePath.ShouldBe("/rerank");
            requestBody = request.Content!.ReadAsStringAsync().Result;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""[{"index":0,"score":0.1},{"index":2,"score":0.9},{"index":1,"score":0.5}]"""),
            };
        });
        var client = new TeiRerankClient(new HttpClient(handler) { BaseAddress = new Uri("http://rerank/") });

        var scores = await client.RerankAsync("which?", ["a", "b", "c"], CancellationToken.None);

        scores.Select(s => s.Index).ShouldBe([2, 1, 0]);
        scores[0].Score.ShouldBe(0.9);
        using var json = JsonDocument.Parse(requestBody!);
        json.RootElement.GetProperty("query").GetString().ShouldBe("which?");
        json.RootElement.GetProperty("texts").GetArrayLength().ShouldBe(3);
        json.RootElement.GetProperty("truncate").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Empty_input_makes_no_request_and_a_server_error_surfaces()
    {
        var calls = 0;
        var handler = new StubHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });
        var client = new TeiRerankClient(new HttpClient(handler) { BaseAddress = new Uri("http://rerank/") });

        (await client.RerankAsync("q", [], CancellationToken.None)).ShouldBeEmpty();
        calls.ShouldBe(0);
        await Should.ThrowAsync<HttpRequestException>(() => client.RerankAsync("q", ["doc"], CancellationToken.None));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
