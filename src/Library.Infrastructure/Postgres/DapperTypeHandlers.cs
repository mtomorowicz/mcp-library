using Dapper;
using Pgvector.Dapper;

namespace Library.Infrastructure.Postgres;

internal static class DapperTypeHandlers
{
    private static int registered;

    public static void Register()
    {
        if (Interlocked.Exchange(ref registered, 1) == 1)
        {
            return;
        }

        SqlMapper.AddTypeHandler(new VectorTypeHandler());
        SqlMapper.AddTypeHandler(new HalfvecTypeHandler());
    }
}
