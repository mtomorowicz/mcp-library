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
        HtmlTables.Flatten($"<table><tr>{cell}</tr></table>").ShouldBe($"<table><tr>{expected}</tr></table>");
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
}
