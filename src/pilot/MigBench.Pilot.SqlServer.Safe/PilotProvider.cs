using Doka.EntityFrameworkCore.SafeMigrations.SqlServer;
using Microsoft.EntityFrameworkCore;

namespace MigBench.Pilot;

public static class PilotProvider
{
    // Used only for scaffolding: no connection is opened, so no real password is needed.
    public const string DesignConnection = "Server=127.0.0.1,1433;Database=mbw1_design;User Id=sa;Password=unused;TrustServerCertificate=True";

    public static void Configure<T>(DbContextOptionsBuilder<T> builder, string connectionString) where T : DbContext
    {
        builder.UseSqlServer(connectionString);
        builder.UseSqlServerSafeMigrations<T>();
    }
}
