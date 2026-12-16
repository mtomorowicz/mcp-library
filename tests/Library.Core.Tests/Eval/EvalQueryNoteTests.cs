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
}
