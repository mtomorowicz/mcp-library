using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class HtmlPrePassTests
{
    [Fact]
    public void Wraps_bare_pre_in_code_and_flattens_inline_markup()
    {
        const string html = "<div><pre class=\"code-area\">x = <b>1</b>   <span class=\"ann\">#1</span>\ny = 2</pre></div>";

        HtmlPrePass.Apply(html).ShouldBe("<div><pre class=\"code-area\"><code>x = 1   #1\ny = 2</code></pre></div>");
    }

    [Fact]
    public void Keeps_existing_pre_code_but_flattens_nested_spans()
    {
        const string html = "<pre><code class=\"language-py\"><span>def</span> f(): pass</code></pre>";

        HtmlPrePass.Apply(html).ShouldBe("<pre><code>def f(): pass</code></pre>");
    }

    [Fact]
    public void Turns_br_into_newlines_and_leaves_entities_alone()
    {
        const string html = "<pre>a &lt; b<br/>c &amp;&amp; d</pre>";

        HtmlPrePass.Apply(html).ShouldBe("<pre><code>a &lt; b\nc &amp;&amp; d</code></pre>");
    }

    [Fact]
    public void Leaves_documents_without_pre_untouched()
    {
        const string html = "<p>Nothing <em>to</em> do</p>";

        HtmlPrePass.Apply(html).ShouldBe(html);
    }
}
