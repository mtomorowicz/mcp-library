using Library.Core.Abstractions;
using Microsoft.ML.Tokenizers;

namespace Library.Core.Tokenization;

/// <summary>
/// Counts tokens exactly as TEI does for bge-m3 (XLM-RoBERTa SentencePiece, with the &lt;s&gt; and &lt;/s&gt; specials),
/// verified against TEI's /tokenize on English, Polish and code samples. The model file is embedded so chunking stays offline.
/// </summary>
public sealed class BgeM3TokenCounter : ITokenCounter
{
    private const string ResourceName = "Library.Core.Tokenization.bge-m3.sentencepiece.model";

    private static readonly Lazy<SentencePieceTokenizer> Tokenizer = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    public int Count(string text) => Tokenizer.Value.CountTokens(text);

    private static SentencePieceTokenizer Load()
    {
        using var stream = typeof(BgeM3TokenCounter).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing");
        // (stream, addBeginOfSentence, addEndOfSentence, specialTokens); the parameter names are not stable across package versions
        return SentencePieceTokenizer.Create(stream, true, true, null);
    }
}
