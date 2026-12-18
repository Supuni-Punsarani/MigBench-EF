// Pilot models shared by the four pilot projects (provider x migration generator).
// MB_STAGE=initial selects the starting model; any other value selects the target model.
// The variable only matters while scaffolding with "dotnet ef migrations add".
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MigBench.Pilot;

public abstract class PilotContext(DbContextOptions options) : DbContext(options)
{
    protected static bool Initial => Environment.GetEnvironmentVariable("MB_STAGE") == "initial";
}

public class User { public int Id { get; set; } }
public class Account { public int Id { get; set; } }
public class Order { public int Id { get; set; } }
public class Member { public int Id { get; set; } }
public class Product { public int Id { get; set; } }
public class Metric { public int Id { get; set; } }

// PILOT-01: nvarchar(200) -> nvarchar(50)
public class S01Context(DbContextOptions<S01Context> o) : PilotContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<User>(e =>
    {
        e.ToTable("Users");
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property<string?>("Bio").HasMaxLength(Initial ? 200 : 50);
    });
}

// PILOT-02: decimal(18,4) -> decimal(18,2)
public class S02Context(DbContextOptions<S02Context> o) : PilotContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Account>(e =>
    {
        e.ToTable("Accounts");
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property<decimal?>("Balance").HasPrecision(18, Initial ? 4 : 2);
    });
}

// PILOT-03: nullable -> NOT NULL. S03B uses the same model; its migration is edited by hand.
public abstract class NullabilityContext(DbContextOptions o) : PilotContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Order>(e =>
    {
        e.ToTable("Orders");
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property<int?>("CustomerId").IsRequired(!Initial);
    });
}
public class S03Context(DbContextOptions<S03Context> o) : NullabilityContext(o);
public class S03BContext(DbContextOptions<S03BContext> o) : NullabilityContext(o);

// PILOT-04: add a unique index
public class S04Context(DbContextOptions<S04Context> o) : PilotContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Member>(e =>
    {
        e.ToTable("Members");
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property<string?>("Email").HasMaxLength(100);
        if (!Initial) e.HasIndex("Email").IsUnique();
    });
}

// PILOT-05: rename FullName -> Name. S05B uses the same model; its migration is edited by hand.
public abstract class RenameContext(DbContextOptions o) : PilotContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Product>(e =>
    {
        e.ToTable("Products");
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property<string?>(Initial ? "FullName" : "Name").HasMaxLength(100);
    });
}
public class S05Context(DbContextOptions<S05Context> o) : RenameContext(o);
public class S05BContext(DbContextOptions<S05BContext> o) : RenameContext(o);

// PILOT-06: string -> int
public class S06Context(DbContextOptions<S06Context> o) : PilotContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Metric>(e =>
    {
        e.ToTable("Metrics");
        e.Property(x => x.Id).ValueGeneratedNever();
        if (Initial) e.Property<string?>("Value").HasMaxLength(50);
        else e.Property<int?>("Value");
    });
}

public abstract class PilotFactory<T> : IDesignTimeDbContextFactory<T> where T : DbContext
{
    public T CreateDbContext(string[] args) =>
        Create(Environment.GetEnvironmentVariable("MB_CONNECTION") ?? PilotProvider.DesignConnection);

    public static T Create(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<T>();
        PilotProvider.Configure(builder, connectionString);
        return (T)Activator.CreateInstance(typeof(T), builder.Options)!;
    }
}

public class S01Factory : PilotFactory<S01Context>;
public class S02Factory : PilotFactory<S02Context>;
public class S03Factory : PilotFactory<S03Context>;
public class S03BFactory : PilotFactory<S03BContext>;
public class S04Factory : PilotFactory<S04Context>;
public class S05Factory : PilotFactory<S05Context>;
public class S05BFactory : PilotFactory<S05BContext>;
public class S06Factory : PilotFactory<S06Context>;

/// <summary>Entry point used by the harness (through reflection, because all four assemblies share these names).</summary>
public static class PilotCatalog
{
    public static DbContext Create(string context, string connectionString) => context switch
    {
        "S01Context" => PilotFactory<S01Context>.Create(connectionString),
        "S02Context" => PilotFactory<S02Context>.Create(connectionString),
        "S03Context" => PilotFactory<S03Context>.Create(connectionString),
        "S03BContext" => PilotFactory<S03BContext>.Create(connectionString),
        "S04Context" => PilotFactory<S04Context>.Create(connectionString),
        "S05Context" => PilotFactory<S05Context>.Create(connectionString),
        "S05BContext" => PilotFactory<S05BContext>.Create(connectionString),
        "S06Context" => PilotFactory<S06Context>.Create(connectionString),
        _ => throw new ArgumentException($"Unknown pilot context {context}")
    };

    public static void Main() { }
}
