using Library.Core.Eval;

namespace Library.Core.Tests.Eval;

public sealed class EvalQueryNoteTests
{
    [Fact]
    public void An_optional_note_rides_along_with_the_query_and_blank_notes_are_dropped()
    {
        const string json = """
            [
              {"id": "q1", "query": "one", "accept": [{"book": "b", "chapter": 1}], "tags": [], "note": "  audited: known miss  "},
              {"id": "q2", "query": "two", "books": ["b"], "accept": [], "tags": [], "note": "   "},
              {"id": "q3", "query": "three", "books": ["b"], "accept": [], "tags": []}
            ]
            """;

        var queries = EvalQuerySet.Parse(json);

        queries.Select(q => q.Note).ShouldBe(["audited: known miss", null, null]);
    }

    [Fact]
    public void The_source_defaults_to_manual_and_accepts_only_manual_or_usage()
    {
        const string json = """
            [
              {"id": "q1", "query": "one", "accept": [{"book": "b", "chapter": 1}], "tags": []},
              {"id": "q2", "query": "two", "books": ["b"], "accept": [], "tags": [], "source": "Usage"}
            ]
            """;

        EvalQuerySet.Parse(json).Select(q => q.Source).ShouldBe(["manual", "usage"]);

        Should.Throw<FormatException>(() => EvalQuerySet.Parse("""[{"id": "q1", "query": "one", "books": ["b"], "accept": [], "tags": [], "source": "guess"}]"""))
            .Message.ShouldContain("source must be manual or usage");
    }
}
