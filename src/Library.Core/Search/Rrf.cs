using Library.Core.Model;

namespace Library.Core.Search;

/// <summary>Reciprocal rank fusion: score(id) = Σ w / (k + rank), rank starting at 1 in each list; every list weighs 1 unless <c>weights</c> says otherwise.</summary>
public static class Rrf
{
    public static IReadOnlyList<FusedCandidate> Fuse(IReadOnlyList<IReadOnlyList<string>> rankedLists, int k, IReadOnlyList<double>? weights = null)
    {
        ArgumentNullException.ThrowIfNull(rankedLists);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);
        if (weights is not null && weights.Count != rankedLists.Count)
        {
            throw new ArgumentException("One weight per ranked list", nameof(weights));
        }
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        var firstSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var listIndex = 0; listIndex < rankedLists.Count; listIndex++)
        {
            var list = rankedLists[listIndex];
            var weight = weights?[listIndex] ?? 1.0;
            if (weight <= 0)
            {
                continue;
            }

            var seenInList = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < list.Count; i++)
            {
                var id = list[i];
                if (!seenInList.Add(id))
                {
                    continue;
                }

                scores[id] = scores.GetValueOrDefault(id) + weight / (k + i + 1);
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
