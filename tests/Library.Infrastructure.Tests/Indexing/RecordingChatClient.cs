using System.Collections.Concurrent;
using Library.Core.Abstractions;

namespace Library.Infrastructure.Tests.Indexing;

/// <summary>Answers with a summary derived from the chapter line of the prompt; can be told to fail for one chapter.</summary>
public sealed class RecordingChatClient : IChatCompletionClient
{
    public ConcurrentBag<(string System, string User)> Prompts { get; } = [];

    public string? FailWhenUserContains { get; set; }

    public Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken)
    {
        Prompts.Add((systemPrompt, userPrompt));
        if (FailWhenUserContains is not null && userPrompt.Contains(FailWhenUserContains, StringComparison.Ordinal))
        {
            throw new HttpRequestException("model down");
        }

        if (systemPrompt.StartsWith("You catalogue", StringComparison.Ordinal))
        {
            var title = userPrompt.Split('\n')[0]["Book: ".Length..];
            return Task.FromResult("```json\n{\"summary\": \"Entry for " + title.Replace("\"", "", StringComparison.Ordinal) + ".\", \"tags\": [\"Agents\", \"not-a-tag\", \"rag\", \"agents\"]}\n```");
        }

        var chapterLine = userPrompt.Split('\n').First(l => l.StartsWith("Chapter ", StringComparison.Ordinal));
        return Task.FromResult($"\"Summary of {chapterLine[(chapterLine.IndexOf(':', StringComparison.Ordinal) + 2)..]}.\"\n\nSecond line to drop.");
    }
}
