using Library.Infrastructure.Conversion.Pdf;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class PdfTextTests
{
    private const string TitlePage = "The Little Fixture Book\nby Ada Fixture\nFirst published 1999\n";
    private const string CopyrightPage = "Copyright (c) 2029, \u00a9 2031 by Ada Fixture. All rights reserved.\nISBN 979-8-9900000-0-1 (paperback)\n";

    [Fact]
    public void The_latest_year_on_a_copyright_line_of_the_isbn_page_is_the_publication_year()
    {
        PdfText.CopyrightYear(TitlePage + "\f" + CopyrightPage).ShouldBe(2031);
        PdfText.CopyrightYear("\u00a9 2020 Someone\nISBN 978-1-394-37314-7\n").ShouldBe(2020);
    }

    [Fact]
    public void Years_on_other_pages_and_pages_without_an_isbn_do_not_count()
    {
        PdfText.CopyrightYear("Copyright 2015 Someone Else\f" + "ISBN 978-1-394-37314-7\nPrinted in 2024\n").ShouldBeNull();
        PdfText.CopyrightYear(TitlePage).ShouldBeNull();
        PdfText.CopyrightYear(null).ShouldBeNull();
    }
}
