using RestauranteApp.Domain.Common;

namespace RestauranteApp.Domain.Entities;

public enum Station { Cocina, Bebidas }

public sealed class Category : TenantEntity
{
    public required string Name { get; set; }
    public int SortOrder { get; set; }
    public List<Product> Products { get; } = [];
}

public sealed class Product : TenantEntity
{
    public Guid CategoryId { get; set; }
    public Category? Category { get; init; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    /// <summary>Precio final al cliente, con impuesto incluido.</summary>
    public decimal Price { get; set; }
    public Station Station { get; set; }
    public bool IsAvailable { get; set; } = true;
    /// <summary>Un producto con ventas no se borra: se archiva.</summary>
    public bool IsArchived { get; set; }
}

public sealed class Zone : TenantEntity
{
    public required string Name { get; set; }
    public int SortOrder { get; set; }
    public List<DiningTable> Tables { get; } = [];
}

public sealed class DiningTable : TenantEntity
{
    public Guid ZoneId { get; set; }
    public Zone? Zone { get; init; }
    public int Number { get; set; }
    public int Seats { get; set; }
    public bool IsArchived { get; set; }
}
