namespace Library.Core.Abstractions;

/// <summary>One chat turn against a text model; used for the generated index, never on the search path.</summary>
public interface IChatCompletionClient
{
    Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken);
}
