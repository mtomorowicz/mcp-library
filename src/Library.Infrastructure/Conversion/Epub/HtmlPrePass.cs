using System.Text.RegularExpressions;

namespace Library.Infrastructure.Conversion.Epub;

/// <summary>
/// Rewrites content documents so pandoc keeps code as code: pandoc 3.x turns a bare <c>&lt;pre&gt;</c> into a paragraph
/// with line breaks and only <c>&lt;pre&gt;&lt;code&gt;</c> into a fenced block. Publisher EPUBs use bare <c>&lt;pre&gt;</c>
/// with inline spans for annotations, so the spans are flattened to text and the content is wrapped in <c>&lt;code&gt;</c>.
/// </summary>
public static partial class HtmlPrePass
{
    public static string Apply(string html) => PreBlock().Replace(html, m =>
    {
        var attributes = m.Groups["attrs"].Value;
        var inner = m.Groups["inner"].Value;
        if (CodeOpen().IsMatch(inner))
        {
            // Already <pre><code>; still flatten any inline markup nested inside the code element.
            inner = CodeOpen().Replace(inner, "", 1);
            inner = CodeClose().Replace(inner, "", 1);
        }

        var text = LineBreak().Replace(inner, "\n");
        text = AnyTag().Replace(text, "");
        return $"<pre{attributes}><code>{text}</code></pre>";
    });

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
