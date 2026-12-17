using Library.Infrastructure;
using Library.Infrastructure.Postgres;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Commands;

/// <summary>
/// The first database access of a command, after its arguments are parsed. Only commands that write migrate: a read such as
/// <c>eval</c> may point at another host's database, which must not change because someone looked at it.
/// </summary>
internal static class DatabaseGate
{
    public static bool TryMigrate(IServiceProvider services) => Reach(() =>
    {
        services.GetRequiredService<MigrationRunner>().Run();
        return true;
    });

    public static bool TryRead(IServiceProvider services) => Reach(() =>
    {
        var schema = services.GetRequiredService<MigrationRunner>().Inspect();
        switch (schema.State)
        {
            case SchemaState.DatabaseOlder:
                Console.Error.WriteLine($"The database schema ({schema.Database ?? "empty"}) is older than this version expects ({schema.Expected}). Start the MCP server of this version or run a writing command such as index to migrate it.");
                return false;
            case SchemaState.DatabaseNewer:
                // Normal after a rollback: migrations stay compatible with the previous release.
                Console.Error.WriteLine($"Warning: the database schema ({schema.Database}) is newer than this version expects ({schema.Expected}).");
                return true;
            default:
                return true;
        }
    });

    private static bool Reach(Func<bool> access)
    {
        try
        {
            return access();
        }
        catch (Exception ex) when (ServiceOutage.Identify(ex, CancellationToken.None) is not null)
        {
            Console.Error.WriteLine("The database is not available: " + ex.GetBaseException().Message);
            return false;
        }
    }
}
