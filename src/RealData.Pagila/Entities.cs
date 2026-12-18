namespace RealData.Pagila;

// Plain classes for 12 Pagila tables, written by hand from the live database. Column names and types follow the
// database exactly. Left out on purpose, because EF Core cannot scaffold or map them without extra work:
//   film.rating (enum), film.special_features (text[]), film.fulltext (tsvector), rental.rental_period (tsrange),
//   the generated columns customer.active, film.rentals_to_breakeven and film.revenue_projection.
// Foreign keys are not modelled: Pagila's key columns are smallint while the keys they point to are int, which
// EF Core 10 rejects. A foreign key can still be added with a hand-written migration operation.

public class Actor { public int ActorId { get; set; } public string FirstName { get; set; } = ""; public string LastName { get; set; } = ""; public DateTime LastUpdate { get; set; } }

public class Category { public int CategoryId { get; set; } public string Name { get; set; } = ""; public DateTime LastUpdate { get; set; } }

public class Language { public int LanguageId { get; set; } public string Name { get; set; } = ""; public DateTime LastUpdate { get; set; } }

public class Country { public int CountryId { get; set; } public string CountryName { get; set; } = ""; public DateTime LastUpdate { get; set; } }

public class City { public int CityId { get; set; } public string CityName { get; set; } = ""; public short CountryId { get; set; } public DateTime LastUpdate { get; set; } }

public class Address
{
    public int AddressId { get; set; }
    public string Street { get; set; } = "";
    public string? Address2 { get; set; }
    public string District { get; set; } = "";
    public short CityId { get; set; }
    public string? PostalCode { get; set; }
    public string Phone { get; set; } = "";
    public DateTime LastUpdate { get; set; }
}

public class Customer
{
    public int CustomerId { get; set; }
    public short StoreId { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? Email { get; set; }
    public short AddressId { get; set; }
    public bool ActiveBool { get; set; }
    public DateOnly CreateDate { get; set; }
    public DateTime? LastUpdate { get; set; }
}

public class Film
{
    public int FilmId { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public int? ReleaseYear { get; set; }
    public short LanguageId { get; set; }
    public short? OriginalLanguageId { get; set; }
    public short RentalDuration { get; set; }
    public decimal RentalRate { get; set; }
    public short? Length { get; set; }
    public decimal ReplacementCost { get; set; }
    public DateTime LastUpdate { get; set; }
}

public class FilmActor { public short ActorId { get; set; } public short FilmId { get; set; } public DateTime LastUpdate { get; set; } }

public class FilmCategory { public short FilmId { get; set; } public short CategoryId { get; set; } public DateTime LastUpdate { get; set; } }

public class Inventory { public int InventoryId { get; set; } public short FilmId { get; set; } public short StoreId { get; set; } public DateTime LastUpdate { get; set; } }

public class Rental { public int RentalId { get; set; } public int InventoryId { get; set; } public short CustomerId { get; set; } public short StaffId { get; set; } public DateTime LastUpdate { get; set; } }
