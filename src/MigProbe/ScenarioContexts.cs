using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace MigProbe;

/// <summary>Builds the DbContext of one benchmark scenario, found by its id in the generated scenario projects.</summary>
public static class ScenarioContexts
{
    public static DbContext Create(string provider, string scenarioId, string connectionString)
    {
        var key = scenarioId.Replace('-', '_');
        var assembly = Assembly.Load($"MigBench.Scenarios.{provider}");
        var type = assembly.GetType($"MigBench.Scenarios.{key}.{key}Context")
                   ?? throw new ArgumentException($"no scenario '{scenarioId}' for {provider}");

        var builder = (DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(type))!;
        if (provider == Connections.SqlServer) builder.UseSqlServer(connectionString);
        else builder.UseNpgsql(connectionString);
        return (DbContext)Activator.CreateInstance(type, builder.Options)!;
    }
}
