using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace RealData.Pagila;

public class PagilaContext : DbContext
{
    public PagilaContext(DbContextOptions<PagilaContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder b)
    {
        const string Stamp = "timestamp without time zone";

        // Every table: snake_case name, serial key (or composite key), last_update stamped with now().
        void Table<T>(string table, string key, string keyColumn) where T : class
        {
            b.Entity<T>(e =>
            {
                e.ToTable(table);
                e.HasKey(key);
                e.Property(key).HasColumnName(keyColumn).ValueGeneratedOnAdd().UseSerialColumn();
                e.Property("LastUpdate").HasColumnName("last_update").HasColumnType(Stamp).HasDefaultValueSql("now()");
            });
        }

        Table<Actor>("actor", "ActorId", "actor_id");
        Table<Category>("category", "CategoryId", "category_id");
        Table<Language>("language", "LanguageId", "language_id");
        Table<Country>("country", "CountryId", "country_id");
        Table<City>("city", "CityId", "city_id");
        Table<Address>("address", "AddressId", "address_id");
        Table<Customer>("customer", "CustomerId", "customer_id");
        Table<Film>("film", "FilmId", "film_id");
        Table<Inventory>("inventory", "InventoryId", "inventory_id");
        Table<Rental>("rental", "RentalId", "rental_id");

        b.Entity<FilmActor>(e =>
        {
            e.ToTable("film_actor"); e.HasKey(x => new { x.ActorId, x.FilmId });
            e.Property(x => x.ActorId).HasColumnName("actor_id"); e.Property(x => x.FilmId).HasColumnName("film_id");
            e.Property(x => x.LastUpdate).HasColumnName("last_update").HasColumnType(Stamp).HasDefaultValueSql("now()");
        });
        b.Entity<FilmCategory>(e =>
        {
            e.ToTable("film_category"); e.HasKey(x => new { x.FilmId, x.CategoryId });
            e.Property(x => x.FilmId).HasColumnName("film_id"); e.Property(x => x.CategoryId).HasColumnName("category_id");
            e.Property(x => x.LastUpdate).HasColumnName("last_update").HasColumnType(Stamp).HasDefaultValueSql("now()");
        });

        b.Entity<Actor>(e => { e.Property(x => x.FirstName).HasColumnName("first_name").HasMaxLength(45); e.Property(x => x.LastName).HasColumnName("last_name").HasMaxLength(45); });
        b.Entity<Category>().Property(x => x.Name).HasColumnName("name").HasMaxLength(25);
        b.Entity<Language>().Property(x => x.Name).HasColumnName("name").HasColumnType("character(20)");
        b.Entity<Country>().Property(x => x.CountryName).HasColumnName("country").HasMaxLength(50);
        b.Entity<City>(e => { e.Property(x => x.CityName).HasColumnName("city").HasMaxLength(50); e.Property(x => x.CountryId).HasColumnName("country_id"); });
        b.Entity<Address>(e =>
        {
            e.Property(x => x.Street).HasColumnName("address").HasMaxLength(50);
            e.Property(x => x.Address2).HasColumnName("address2").HasMaxLength(50);
            e.Property(x => x.District).HasColumnName("district").HasMaxLength(20);
            e.Property(x => x.CityId).HasColumnName("city_id");
            e.Property(x => x.PostalCode).HasColumnName("postal_code").HasMaxLength(10);
            e.Property(x => x.Phone).HasColumnName("phone").HasMaxLength(20);
        });
        b.Entity<Customer>(e =>
        {
            e.Property(x => x.StoreId).HasColumnName("store_id");
            e.Property(x => x.FirstName).HasColumnName("first_name").HasMaxLength(45);
            e.Property(x => x.LastName).HasColumnName("last_name").HasMaxLength(45);
            e.Property(x => x.Email).HasColumnName("email").HasMaxLength(50);
            e.Property(x => x.AddressId).HasColumnName("address_id");
            e.Property(x => x.ActiveBool).HasColumnName("activebool").HasDefaultValue(true);
            e.Property(x => x.CreateDate).HasColumnName("create_date").HasColumnType("date").HasDefaultValueSql("CURRENT_DATE");
        });
        b.Entity<Film>(e =>
        {
            e.Property(x => x.Title).HasColumnName("title").HasMaxLength(255);
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.ReleaseYear).HasColumnName("release_year").HasColumnType("year");
            e.Property(x => x.LanguageId).HasColumnName("language_id");
            e.Property(x => x.OriginalLanguageId).HasColumnName("original_language_id");
            e.Property(x => x.RentalDuration).HasColumnName("rental_duration").HasDefaultValue((short)3);
            e.Property(x => x.RentalRate).HasColumnName("rental_rate").HasPrecision(4, 2).HasDefaultValue(4.99m);
            e.Property(x => x.Length).HasColumnName("length");
            e.Property(x => x.ReplacementCost).HasColumnName("replacement_cost").HasPrecision(5, 2).HasDefaultValue(19.99m);
        });
        b.Entity<Inventory>(e => { e.Property(x => x.FilmId).HasColumnName("film_id"); e.Property(x => x.StoreId).HasColumnName("store_id"); });
        b.Entity<Rental>(e =>
        {
            e.Property(x => x.InventoryId).HasColumnName("inventory_id");
            e.Property(x => x.CustomerId).HasColumnName("customer_id");
            e.Property(x => x.StaffId).HasColumnName("staff_id");
        });
    }
}

/// <summary>Lets <c>dotnet ef</c> create the context without a startup host.</summary>
public class PagilaContextFactory : IDesignTimeDbContextFactory<PagilaContext>
{
    public PagilaContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PagilaContext>().UseNpgsql(Connection.String()).Options);
}

static class Connection
{
    public static string String() =>
        Environment.GetEnvironmentVariable("PAGILA_CONNECTION")
        ?? $"Host=localhost;Port=5432;Database=pagila;Username=postgres;Password={DevDatabase.Password("POSTGRES_PASSWORD")}";
}
