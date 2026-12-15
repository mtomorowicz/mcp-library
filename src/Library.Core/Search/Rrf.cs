using Library.Core.Model;

namespace Library.Core.Search;

/// <summary>Reciprocal rank fusion: score(id) = Σ 1 / (k + rank), rank starting at 1 in each list.</summary>
public static class Rrf
{
    public static IReadOnlyList<FusedCandidate> Fuse(IReadOnlyList<IReadOnlyList<string>> rankedLists, int k)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        var firstSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var list in rankedLists)
        {
            var seenInList = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < list.Count; i++)
            {
                var id = list[i];
                if (!seenInList.Add(id))
                {
                    continue;
                }

                scores[id] = scores.GetValueOrDefault(id) + 1.0 / (k + i + 1);
                firstSeen.TryAdd(id, firstSeen.Count);
            }
        }

        // Equal scores keep the order of first appearance, so the result is deterministic and the first list wins ties.
        return scores
            .Select(pair => new FusedCandidate(pair.Key, pair.Value))
            .OrderByDescending(c => c.Score)
            .ThenBy(c => firstSeen[c.Id])
            .ToList();
    }
}
