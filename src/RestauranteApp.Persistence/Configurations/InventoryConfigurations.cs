using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Persistence.Configurations;

internal sealed class InventoryItemConfiguration : IEntityTypeConfiguration<InventoryItem>
{
    public void Configure(EntityTypeBuilder<InventoryItem> b)
    {
        b.ToTable("inventory_items", t => t.HasCheckConstraint("ck_inventory_items_stock", "stock >= 0"));
        b.HasAppId();
        b.Property(i => i.Name).HasMaxLength(120);
        b.Property(i => i.Unit).HasConversion<string>().HasMaxLength(20);
        b.Property(i => i.Stock).HasPrecision(14, 3);
        b.Property(i => i.MinStock).HasPrecision(14, 3);
        b.Property(i => i.AverageCost).HasPrecision(14, 4);
        b.HasIndex(i => new { i.TenantId, i.Name }).IsUnique().HasFilter("is_archived = false");
    }
}

internal sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> b)
    {
        b.ToTable("stock_movements");
        b.HasAppId();
        b.Property(m => m.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(m => m.Quantity).HasPrecision(14, 3);
        b.Property(m => m.StockAfter).HasPrecision(14, 3);
        b.Property(m => m.UnitCost).HasPrecision(14, 4);
        b.Property(m => m.Reason).HasMaxLength(200);
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(m => m.ItemId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(m => m.User).WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<OrderItem>().WithMany().HasForeignKey(m => m.OrderItemId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Purchase>().WithMany().HasForeignKey(m => m.PurchaseId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(m => new { m.TenantId, m.ItemId, m.CreatedAt });
        b.HasIndex(m => new { m.TenantId, m.OrderItemId });
        // Las mermas son pocas frente a los consumos: el reporte no recorre todos los movimientos.
        b.HasIndex(m => new { m.TenantId, m.CreatedAt }).HasFilter("kind = 'Merma'").HasDatabaseName("ix_stock_movements_waste");
    }
}

internal sealed class PurchaseConfiguration : IEntityTypeConfiguration<Purchase>
{
    public void Configure(EntityTypeBuilder<Purchase> b)
    {
        b.ToTable("purchases");
        b.HasAppId();
        b.Property(p => p.Supplier).HasMaxLength(120);
        b.Property(p => p.Total).HasPrecision(14, 2);
        b.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(p => new { p.TenantId, p.CreatedAt });
    }
}

internal sealed class RecipeLineConfiguration : IEntityTypeConfiguration<RecipeLine>
{
    public void Configure(EntityTypeBuilder<RecipeLine> b)
    {
        b.ToTable("recipe_lines");
        b.HasAppId();
        b.Property(l => l.Quantity).HasPrecision(14, 3);
        b.HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(l => l.Item).WithMany().HasForeignKey(l => l.ItemId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(l => new { l.TenantId, l.ProductId, l.ItemId }).IsUnique();
        b.HasIndex(l => new { l.TenantId, l.ItemId });
    }
}
