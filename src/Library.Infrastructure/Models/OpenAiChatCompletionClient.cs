using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Library.Core.Abstractions;

namespace Library.Infrastructure.Models;

/// <summary>POSTs <c>chat/completions</c> in the OpenAI shape, which LiteLLM, vLLM and Ollama all serve.</summary>
internal sealed class OpenAiChatCompletionClient(HttpClient http, string model, int maxOutputTokens) : IChatCompletionClient
{
    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken)
    {
        var request = new ChatRequest(model, [new("system", systemPrompt), new("user", userPrompt)], Temperature: 0.2, MaxTokens: maxOutputTokens);
        using var response = await http.PostAsJsonAsync("chat/completions", request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"{(int)response.StatusCode} from the chat endpoint: {Truncate(detail)}", null, response.StatusCode);
        }

        var body = await response.Content.ReadFromJsonAsync<ChatResponse>(cancellationToken).ConfigureAwait(false);
        var content = body?.Choices is [{ Message.Content: { } text }, ..] ? text.Trim() : "";
        return content.Length > 0 ? content : throw new InvalidOperationException("The chat endpoint returned no content");
    }

    private static string Truncate(string text) => text.Length <= 300 ? text : text[..300] + "…";

    private sealed record ChatRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] IReadOnlyList<ChatMessage> Messages,
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("max_tokens")] int MaxTokens);

    private sealed record ChatMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record ChatResponse([property: JsonPropertyName("choices")] IReadOnlyList<ChatChoice>? Choices);

    private sealed record ChatChoice([property: JsonPropertyName("message")] ChatMessage? Message);
}
