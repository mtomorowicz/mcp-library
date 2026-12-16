using Library.Core.Search;

namespace Library.Core.Tests.Search;

public sealed class RrfTests
{
    [Fact]
    public void Scores_are_the_sum_of_reciprocal_ranks_and_ids_in_both_lists_rise()
    {
        var fused = Rrf.Fuse([["a", "b", "c"], ["c", "d"]], k: 60);

        fused.Select(f => f.Id).ShouldBe(["c", "a", "b", "d"]);
        fused[0].Score.ShouldBe(1.0 / 63 + 1.0 / 61, 1e-12);
        fused[1].Score.ShouldBe(1.0 / 61, 1e-12);
        fused[3].Score.ShouldBe(1.0 / 62, 1e-12);
    }

    [Fact]
    public void Ties_keep_first_appearance_order_so_the_first_list_wins()
    {
        var fused = Rrf.Fuse([["x", "y"], ["y2", "x2"]], k: 10);

        // x and y2 tie at 1/11, y and x2 tie at 1/12; within a tie the earlier-seen id comes first.
        fused.Select(f => f.Id).ShouldBe(["x", "y2", "y", "x2"]);
    }

    [Fact]
    public void A_single_list_keeps_its_order_and_an_empty_list_contributes_nothing()
    {
        Rrf.Fuse([["p", "q", "r"], []], k: 60).Select(f => f.Id).ShouldBe(["p", "q", "r"]);
        Rrf.Fuse([[], []], k: 60).ShouldBeEmpty();
    }

    [Fact]
    public void Repeated_id_inside_one_list_counts_once_and_k_must_be_positive()
    {
        var fused = Rrf.Fuse([["a", "a", "b"]], k: 60);
        fused.Select(f => f.Id).ShouldBe(["a", "b"]);
        fused[0].Score.ShouldBe(1.0 / 61, 1e-12);
        fused[1].Score.ShouldBe(1.0 / 63, 1e-12);

        Should.Throw<ArgumentOutOfRangeException>(() => Rrf.Fuse([["a"]], k: 0));
    }

    [Fact]
    public void Weights_scale_a_list_and_zero_drops_it()
    {
        var weighted = Rrf.Fuse([["a", "b"], ["b", "c"]], k: 10, weights: [1.0, 0.5]);
        weighted.Select(f => f.Id).ShouldBe(["b", "a", "c"]);
        weighted[0].Score.ShouldBe(1.0 / 12 + 0.5 / 11, 1e-12);
        weighted[2].Score.ShouldBe(0.5 / 12, 1e-12);

        Rrf.Fuse([["a", "b"], ["c"]], k: 10, weights: [1.0, 0.0]).Select(f => f.Id).ShouldBe(["a", "b"]);
        Should.Throw<ArgumentException>(() => Rrf.Fuse([["a"], ["b"]], k: 10, weights: [1.0]));
    }

    [Fact]
    public void Smaller_k_rewards_top_ranks_more_strongly()
    {
        // Lexical rank 1 against dense ranks 2 and 3 for the same id: with small k the single top rank wins, with large k the pair wins.
        IReadOnlyList<IReadOnlyList<string>> lists = [["twice", "once"], ["twice2", "twice"]];
        var strict = Rrf.Fuse(lists, k: 1);
        var loose = Rrf.Fuse(lists, k: 1000);

        strict.Select(f => f.Id).ShouldBe(["twice", "twice2", "once"]);
        loose[0].Id.ShouldBe("twice");
        (loose[0].Score - loose[1].Score).ShouldBeLessThan(strict[0].Score - strict[1].Score);
    }
}
