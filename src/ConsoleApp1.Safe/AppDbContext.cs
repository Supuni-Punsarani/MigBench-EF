using Doka.EntityFrameworkCore.SafeMigrations;
using Doka.EntityFrameworkCore.SafeMigrations.SqlServer;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

public class AppDbContext : DbContext
{
    public static readonly string Conn = $"Server=localhost,1433;Database=pilot_safe;User Id=sa;Password={DevDatabase.SaPassword()};TrustServerCertificate=True";

    public AppDbContext() { }
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Customer> Customers => Set<Customer>();

    protected override void OnConfiguring(DbContextOptionsBuilder o)
    {
        if (!o.IsConfigured)
        {
            o.UseSqlServer(Conn);
            o.UseSqlServerSafeMigrations<AppDbContext>();
        }
    }

    protected override void OnModelCreating(ModelBuilder b) =>
        b.Entity<Customer>().Property(c => c.Name).HasMaxLength(50);
}

public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var b = new DbContextOptionsBuilder<AppDbContext>();
        b.UseSqlServer(AppDbContext.Conn);
        b.UseSqlServerSafeMigrations<AppDbContext>();
        return new AppDbContext(b.Options);
    }
}
