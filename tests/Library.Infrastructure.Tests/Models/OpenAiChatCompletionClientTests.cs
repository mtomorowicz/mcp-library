using System.Net;
using System.Text.Json;
using Library.Infrastructure.Models;

namespace Library.Infrastructure.Tests.Models;

public sealed class OpenAiChatCompletionClientTests
{
    [Fact]
    public async Task Posts_system_and_user_messages_for_the_configured_model_and_returns_the_trimmed_content()
    {
        string? requestBody = null;
        HttpRequestMessage? sent = null;
        var handler = new StubHandler(request =>
        {
            sent = request;
            requestBody = request.Content!.ReadAsStringAsync().Result;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"index":0,"message":{"role":"assistant","content":"  Covers X and Y.\n"}}]}"""),
            };
        });
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://litellm:4000/v1/") };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "sk-test");
        var client = new OpenAiChatCompletionClient(http, "local-model", 777);

        var reply = await client.CompleteAsync("be brief", "summarise this", CancellationToken.None);

        reply.ShouldBe("Covers X and Y.");
        sent!.RequestUri!.ToString().ShouldBe("http://litellm:4000/v1/chat/completions");
        sent.Headers.Authorization!.Parameter.ShouldBe("sk-test");
        using var json = JsonDocument.Parse(requestBody!);
        json.RootElement.GetProperty("model").GetString().ShouldBe("local-model");
        json.RootElement.GetProperty("max_tokens").GetInt32().ShouldBe(777);
        var messages = json.RootElement.GetProperty("messages").EnumerateArray().ToList();
        messages.Count.ShouldBe(2);
        messages[0].GetProperty("role").GetString().ShouldBe("system");
        messages[1].GetProperty("content").GetString().ShouldBe("summarise this");
    }

    [Fact]
    public async Task Empty_content_and_error_statuses_surface_as_exceptions_with_the_server_detail()
    {
        var empty = new OpenAiChatCompletionClient(new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"choices":[{"message":{"role":"assistant","content":""}}]}"""),
        })) { BaseAddress = new Uri("http://x/") }, "m", 100);
        await Should.ThrowAsync<InvalidOperationException>(() => empty.CompleteAsync("s", "u", CancellationToken.None));

        var failing = new OpenAiChatCompletionClient(new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent("""{"error":"model not loaded"}"""),
        })) { BaseAddress = new Uri("http://x/") }, "m", 100);
        var ex = await Should.ThrowAsync<HttpRequestException>(() => failing.CompleteAsync("s", "u", CancellationToken.None));
        ex.Message.ShouldContain("502");
        ex.Message.ShouldContain("model not loaded");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
