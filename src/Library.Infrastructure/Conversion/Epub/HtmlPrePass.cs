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

    public static string Apply(string html) => PreBlock().Replace(html, m =>
    {
        var attributes = m.Groups["attrs"].Value;
        var inner = m.Groups["inner"].Value;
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
        return $"<pre{ClassAttribute().Replace(attributes, "")} class=\"{CodeLanguages.Find(classes) ?? NoLanguage}\"><code>{text}</code></pre>";
    });

    private static string[] ClassesOf(string tag) =>
        ClassAttribute().Match(tag) is { Success: true } match ? match.Groups["value"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : [];

    [GeneratedRegex(@"\sclass\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex ClassAttribute();

    [GeneratedRegex(@"<pre(?<attrs>[^>]*)>(?<inner>.*?)</pre\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex PreBlock();

    [GeneratedRegex(@"^\s*<code[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex CodeOpen();

    [GeneratedRegex(@"</code\s*>\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex CodeClose();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex AnyTag();
}
