using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class HtmlPrePassTests
{
    [Fact]
    public void Wraps_bare_pre_in_code_and_flattens_inline_markup()
    {
        const string html = "<div><pre class=\"code-area\">x = <b>1</b>   <span class=\"ann\">#1</span>\ny = 2</pre></div>";

        HtmlPrePass.Apply(html).ShouldBe("<div><pre class=\"code\"><code>x = 1   #1\ny = 2</code></pre></div>");
    }

    [Fact]
    public void Keeps_existing_pre_code_but_flattens_nested_spans()
    {
        const string html = "<pre><code class=\"language-py\"><span>def</span> f(): pass</code></pre>";

        HtmlPrePass.Apply(html).ShouldBe("<pre class=\"py\"><code>def f(): pass</code></pre>");
    }

    // pandoc writes the first class after the fence, and fences nothing that has no class.
    [Theory]
    [InlineData("<pre>x</pre>", "<pre class=\"code\"><code>x</code></pre>")]
    [InlineData("<pre><code>x</code></pre>", "<pre class=\"code\"><code>x</code></pre>")]
    [InlineData("<pre class=\"programlisting\"><code class=\"hljs language-tla\">x</code></pre>", "<pre class=\"tla\"><code>x</code></pre>")]
    [InlineData("<pre class=\"sourceCode zig\" id=\"l1\">x</pre>", "<pre id=\"l1\" class=\"zig\"><code>x</code></pre>")]
    [InlineData("<pre class='lang-tlaplus'>x</pre>", "<pre class=\"tla\"><code>x</code></pre>")]
    [InlineData("<PRE CLASS=PlusCal>x</PRE>", "<pre class=\"pluscal\"><code>x</code></pre>")]
    [InlineData("<pre data-class=\"rust\">x</pre>", "<pre data-class=\"rust\" class=\"code\"><code>x</code></pre>")]
    public void Every_block_gets_one_class_its_language_when_a_class_names_one(string html, string expected)
    {
        HtmlPrePass.Apply(html).ShouldBe(expected);
    }

    [Fact]
    public void Turns_br_into_newlines_and_leaves_entities_alone()
    {
        const string html = "<pre>a &lt; b<br/>c &amp;&amp; d</pre>";

        HtmlPrePass.Apply(html).ShouldBe("<pre class=\"code\"><code>a &lt; b\nc &amp;&amp; d</code></pre>");
    }

    [Fact]
    public void Leaves_documents_without_pre_untouched()
    {
        const string html = "<p>Nothing <em>to</em> do</p>";

        HtmlPrePass.Apply(html).ShouldBe(html);
    }
}
