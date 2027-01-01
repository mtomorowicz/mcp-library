using System.Text;
using System.Text.RegularExpressions;
using Library.Infrastructure.Markdown;

namespace Library.Infrastructure.Conversion.Epub;

/// <summary>
/// Rewrites content documents so pandoc keeps code as code. pandoc 3.x turns a bare <c>&lt;pre&gt;</c> into a paragraph
/// with line breaks, a <c>&lt;pre&gt;&lt;code&gt;</c> without a class into an indented block, and only one with a class
/// into a fenced block; the normaliser and the chunker keep nothing but fences whole. Publisher EPUBs use bare
/// <c>&lt;pre&gt;</c> with inline spans for annotations, so the spans are flattened to text, the content is wrapped in
/// <c>&lt;code&gt;</c>, and the block gets one class: its language when a class of either element names one.
/// </summary>
public static partial class HtmlPrePass
{
    private const string NoLanguage = "code";

    public static string Apply(string html)
    {
        var output = new StringBuilder();
        var written = 0;
        while (PreOpen().Match(html, written) is { Success: true } open)
        {
            // Read by hand rather than as one pattern: when this block is never closed no later one is either, and
            // a pattern would look for the end once for every <pre> of the page.
            var close = PreClose().Match(html, open.Index + open.Length);
            if (!close.Success)
            {
                break;
            }

            output.Append(html, written, open.Index - written)
                .Append(Block(open.Groups["attrs"].Value, html[(open.Index + open.Length)..close.Index]));
            written = close.Index + close.Length;
        }

        return written == 0 ? html : output.Append(html, written, html.Length - written).ToString();
    }

    private static string Block(string attributes, string inner)
    {
        var classes = ClassesOf(attributes);
        if (CodeOpen().Match(inner) is { Success: true } code)
        {
            // Already <pre><code>; still flatten any inline markup nested inside the code element.
            classes = [.. ClassesOf(code.Value), .. classes];
            inner = inner[code.Length..];
            inner = CodeClose().Replace(inner, "", 1);
        }

        var text = LineBreak().Replace(inner, "\n");
        text = AnyTag().Replace(text, "");
        return $"<pre{ClassAttribute().Replace(attributes, "")} class=\"{CodeLanguages.Find(classes, cssClasses: true) ?? NoLanguage}\"><code>{text}</code></pre>";
    }

    private static string[] ClassesOf(string tag) =>
        ClassAttribute().Match(tag) is { Success: true } match ? match.Groups["value"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : [];

    [GeneratedRegex(@"\sclass\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'>]+))", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex ClassAttribute();

    [GeneratedRegex(@"<pre(?<attrs>(?:\s[^<>]*)?)>", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex PreOpen();

    [GeneratedRegex(@"</pre\s*>", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex PreClose();

    [GeneratedRegex(@"^\s*<code[^>]*>", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex CodeOpen();

    [GeneratedRegex(@"</code\s*>\s*$", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex CodeClose();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex LineBreak();

    [GeneratedRegex(@"<[^<>]+>", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex AnyTag();
}
