using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class HtmlTablesTests
{
    [Theory]
    [InlineData("<td>x<br/>y</td>", "<td>x y</td>")]
    [InlineData("<td><p>one</p><p>two</p></td>", "<td>one  two</td>")]
    [InlineData("<th><div>Operator</div></th>", "<th>Operator</th>")]
    [InlineData("<td><ul><li>a</li><li>b <em>c</em></li></ul></td>", "<td>\u2022 a  \u2022 b <em>c</em></td>")]
    [InlineData("<td><pre class=\"tla\"><code>Init == x = 0\n  /\\ y = 1\n</code></pre></td>", "<td><code>Init == x = 0 /\\ y = 1</code></td>")]
    [InlineData("<TD class=\"a\"><P>x</P></TD>", "<TD class=\"a\">x</TD>")]
    public void A_cell_keeps_its_content_and_loses_its_blocks(string cell, string expected)
    {
        HtmlTables.Flatten($"<table><tr><td>name</td>{cell}</tr></table>").ShouldBe($"<table><tr><td>name</td>{expected}</tr></table>");
    }

    [Theory]
    [InlineData("<p>No table <br/> here</p>")]
    [InlineData("<table><tr><td>plain <code>[]P</code> and <a href=\"#x\">a link</a></td></tr></table>")]
    [InlineData("<table><tr><td><p>outer</p><table><tr><td>inner</td></tr></table></td></tr></table>")]
    [InlineData("<table><tr><td><p>never closed")]
    public void What_needs_no_change_or_cannot_be_helped_stays_as_written(string html)
    {
        HtmlTables.Flatten(html).ShouldBe(html);
    }

    [Fact]
    public void Only_the_innermost_cells_of_nested_tables_are_flattened()
    {
        HtmlTables.Flatten("<table><tr><td><table><tr><td><p>inner</p></td></tr></table></td><td><p>next</p></td></tr></table>")
            .ShouldBe("<table><tr><td><table><tr><td>inner</td></tr></table></td><td>next</td></tr></table>");
    }

    [Fact]
    public void A_page_of_unclosed_cells_is_read_once()
    {
        var html = string.Concat(Enumerable.Repeat("<td><p>x", 200_000));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        HtmlTables.Flatten(html).ShouldBe(html);

        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void A_cell_with_a_block_that_is_never_closed_and_a_page_of_spaces_is_read_in_little_time()
    {
        var html = "<table><tr><td><pre>" + new string(' ', 200_000) + "</td></tr></table>";

        var watch = System.Diagnostics.Stopwatch.StartNew();
        HtmlTables.Flatten(html);

        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(
        "<p>a</p><table class=\"listing\"><tbody><tr><td><pre class=\"code\"><code>def f():\n    return 1\n</code></pre></td></tr></tbody></table><p>b</p>",
        "<p>a</p><pre class=\"code\"><code>def f():\n    return 1\n</code></pre><p>b</p>")]
    [InlineData(
        "<table><caption>Listing 2. The <em>clock</em></caption><tr><td><pre>x</pre></td></tr></table>",
        "<p>Listing 2. The <em>clock</em></p><pre>x</pre>")]
    [InlineData(
        "<table class=\"highlighttable\"><tr><td class=\"linenos\"><div class=\"linenodiv\"><pre>1\n2</pre></div></td><td class=\"code\"><div class=\"highlight\"><pre>Init == x = 0\nNext == x' = x + 1</pre></div></td></tr></table>",
        "<div class=\"highlight\"><pre>Init == x = 0\nNext == x' = x + 1</pre></div>")]
    [InlineData(
        "<table><tr><td>note</td><td><table><tr><td><pre>inner\ncode</pre></td></tr></table></td></tr></table>",
        "<table><tr><td>note</td><td><code>inner code</code></td></tr></table>")]
    public void A_table_that_only_frames_a_listing_gives_way_to_the_listing(string html, string expected)
    {
        HtmlTables.Flatten(html).ShouldBe(expected);
    }

    [Theory]
    [InlineData("<table><tr><td>one cell, no listing</td></tr></table>", "one cell, no listing")]
    [InlineData("<table><tr><td>call</td><td><pre>f(x)</pre></td></tr></table>", "call")]
    [InlineData("<table><tr><td>1</td><td><pre>a</pre></td></tr><tr><td>2</td><td><pre>b</pre></td></tr></table>", "<td>2</td>")]
    [InlineData("<table><tr><td><pre>never closed</td></tr>", "never closed")]
    [InlineData("<table><tr><td><pre>5</pre></td><td><pre>120</pre></td></tr></table>", "5")]
    [InlineData("<table><tr><td>404</td><td><pre>Not Found</pre></td></tr></table>", "404")]
    [InlineData("<table><tr><td>2024</td></tr><tr><td><pre>x = 1</pre></td></tr></table>", "2024")]
    [InlineData("<table><tr><th>3</th><td><p>Run this:</p><pre>make install</pre></td></tr></table>", "<th>3</th>")]
    [InlineData("<table><tr><td><pre>a</pre></td></tr><p>Paragraph one.</p><h2>Heading</h2></table>", "Paragraph one.")]
    [InlineData("<table><tr><td><pre>a</pre></td></tr><caption>Said after the rows</caption></table>", "Said after the rows")]
    [InlineData("<table>stray<tr><td><pre>a</pre></td></tr></table>", "stray")]
    [InlineData("<table><tr><td><pre>1\n3</pre></td><td><pre>a\nb</pre></td></tr></table>", "3")]
    public void A_real_table_with_code_in_it_stays_a_table_and_keeps_what_it_says(string html, string kept)
    {
        var flattened = HtmlTables.Flatten(html);

        flattened.ShouldStartWith("<table>");
        flattened.ShouldContain(kept);
    }

    [Fact]
    public void Line_numbers_without_a_class_are_known_by_counting_the_lines_of_the_listing()
    {
        HtmlTables.Flatten("<table><tr><td><pre>7\n8\n9</pre></td><td><pre>a\nb\nc\n</pre></td></tr></table>").ShouldBe("<pre>a\nb\nc\n</pre>");
        HtmlTables.Flatten("<table><tr><td><pre>1\n2\n3</pre></td><td><pre class=\"code\"><code>a = 1\nb = 2\nc = 3\n</code></pre></td></tr></table>")
            .ShouldBe("<pre class=\"code\"><code>a = 1\nb = 2\nc = 3\n</code></pre>");
    }
}
