using Microsoft.EntityFrameworkCore;

public class AppDbContext : DbContext
{
    public AppDbContext() { }
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Customer> Customers => Set<Customer>();

    protected override void OnConfiguring(DbContextOptionsBuilder o)
    {
        if (!o.IsConfigured)
            o.UseSqlServer($"Server=localhost,1433;Database=pilot;User Id=sa;Password={DevDatabase.SaPassword()};TrustServerCertificate=True");
    }

    protected override void OnModelCreating(ModelBuilder b) =>
        b.Entity<Customer>().Property(c => c.Name).HasMaxLength(50);
}
