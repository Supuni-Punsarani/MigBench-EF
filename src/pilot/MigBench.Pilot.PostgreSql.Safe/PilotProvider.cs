using Doka.EntityFrameworkCore.SafeMigrations.PostgreSql;
using Microsoft.EntityFrameworkCore;

namespace MigBench.Pilot;

public static class PilotProvider
{
    // Used only for scaffolding: no connection is opened, so no real password is needed.
    public const string DesignConnection = "Host=127.0.0.1;Database=mbw1_design;Username=postgres";

    public static void Configure<T>(DbContextOptionsBuilder<T> builder, string connectionString) where T : DbContext
    {
        builder.UseNpgsql(connectionString);
        builder.UsePostgreSqlSafeMigrations<T>();
    }
}
