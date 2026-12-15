using Pgvector;

namespace Library.Infrastructure.Postgres;

internal static class HalfVectors
{
    public static HalfVector FromFloats(ReadOnlyMemory<float> embedding)
    {
        var halves = new Half[embedding.Length];
        var span = embedding.Span;
        for (var i = 0; i < halves.Length; i++)
        {
            halves[i] = (Half)span[i];
        }

        return new HalfVector(halves);
    }

    public static float[] ToFloats(HalfVector vector)
    {
        var halves = vector.Memory.Span;
        var floats = new float[halves.Length];
        for (var i = 0; i < floats.Length; i++)
        {
            floats[i] = (float)halves[i];
        }

        return floats;
    }
}
