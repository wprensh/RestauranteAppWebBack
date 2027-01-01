using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Persistence.Configurations;

internal static class Shared
{
    /// <summary>Id generado en la aplicación (uuid v7) e índices que empiezan por tenant_id.</summary>
    public static void HasAppId<T>(this EntityTypeBuilder<T> b) where T : Entity
    {
        b.HasKey(e => e.Id);
        b.Property(e => e.Id).ValueGeneratedNever();
    }

    /// <summary>Concurrencia optimista con la columna de sistema xmin.</summary>
    public static void HasRowVersion<T>(this EntityTypeBuilder<T> b) where T : class =>
        b.Property<uint>("Version").HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
}

internal sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> b)
    {
        b.ToTable("tenants");
        b.HasAppId();
        b.Property(t => t.Name).HasMaxLength(120);
        b.Property(t => t.Slug).HasMaxLength(40);
        b.HasIndex(t => t.Slug).IsUnique();
        b.Property(t => t.Settings).HasColumnType("jsonb").HasConversion(
            v => JsonSerializer.Serialize(v, JsonSerializerOptions.Web),
            v => JsonSerializer.Deserialize<TenantSettings>(v, JsonSerializerOptions.Web)!,
            new ValueComparer<TenantSettings>(
                (x, y) => JsonSerializer.Serialize(x, JsonSerializerOptions.Web)
                    == JsonSerializer.Serialize(y, JsonSerializerOptions.Web),
                v => JsonSerializer.Serialize(v, JsonSerializerOptions.Web).GetHashCode(),
                v => JsonSerializer.Deserialize<TenantSettings>(
                    JsonSerializer.Serialize(v, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!));
    }
}

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.ToTable("users");
        b.HasAppId();
        b.Property(u => u.Name).HasMaxLength(120);
        b.Property(u => u.Email).HasMaxLength(200);
        b.Property(u => u.PasswordHash).HasMaxLength(300);
        b.Property(u => u.Role).HasConversion<string>().HasMaxLength(20);
        b.HasIndex(u => new { u.TenantId, u.Email }).IsUnique();
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("refresh_tokens");
        b.HasAppId();
        b.HasRowVersion();
        b.Property(t => t.TokenHash).HasMaxLength(64);
        b.HasIndex(t => new { t.TenantId, t.TokenHash }).IsUnique();
        b.HasIndex(t => new { t.TenantId, t.FamilyId });
        b.HasOne(t => t.User).WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> b)
    {
        b.ToTable("categories");
        b.HasAppId();
        b.Property(c => c.Name).HasMaxLength(80);
        b.HasIndex(c => new { c.TenantId, c.SortOrder });
        b.HasMany(c => c.Products).WithOne(p => p.Category).HasForeignKey(p => p.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> b)
    {
        b.ToTable("products");
        b.HasAppId();
        b.Property(p => p.Name).HasMaxLength(120);
        b.Property(p => p.Description).HasMaxLength(300);
        b.Property(p => p.Price).HasPrecision(12, 2);
        b.Property(p => p.Station).HasConversion<string>().HasMaxLength(20);
        b.HasIndex(p => new { p.TenantId, p.CategoryId });
    }
}

internal sealed class ZoneConfiguration : IEntityTypeConfiguration<Zone>
{
    public void Configure(EntityTypeBuilder<Zone> b)
    {
        b.ToTable("zones");
        b.HasAppId();
        b.Property(z => z.Name).HasMaxLength(80);
        b.HasIndex(z => new { z.TenantId, z.SortOrder });
        b.HasMany(z => z.Tables).WithOne(t => t.Zone).HasForeignKey(t => t.ZoneId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DiningTableConfiguration : IEntityTypeConfiguration<DiningTable>
{
    public void Configure(EntityTypeBuilder<DiningTable> b)
    {
        b.ToTable("dining_tables");
        b.HasAppId();
        b.HasIndex(t => new { t.TenantId, t.Number }).IsUnique().HasFilter("is_archived = false");
        b.HasIndex(t => new { t.TenantId, t.ZoneId });
    }
}

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> b)
    {
        b.ToTable("orders");
        b.HasAppId();
        b.HasRowVersion();
        b.Ignore(o => o.IsOpen);
        b.Ignore(o => o.Total);
        b.Ignore(o => o.HasConsumption);
        b.Ignore(o => o.Balance);
        b.Property(o => o.PaidAmount).HasPrecision(12, 2);
        b.HasIndex(o => new { o.TenantId, o.ClosedAt });
        b.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
        b.HasOne(o => o.Table).WithMany().HasForeignKey(o => o.TableId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(o => o.Waiter).WithMany().HasForeignKey(o => o.WaiterId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(o => o.Items).WithOne().HasForeignKey(i => i.OrderId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(o => o.Tickets).WithOne(t => t.Order).HasForeignKey(t => t.OrderId).OnDelete(DeleteBehavior.Cascade);
        // Una sola cuenta abierta por mesa, aunque dos personas la abran al mismo tiempo.
        b.HasIndex(o => new { o.TenantId, o.TableId }).IsUnique().HasFilter("closed_at IS NULL");
        b.HasIndex(o => new { o.TenantId, o.OpenedAt });
    }
}

internal sealed class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> b)
    {
        b.ToTable("order_items");
        b.HasAppId();
        // Evita que dos envíos simultáneos manden el mismo producto dos veces a cocina.
        b.HasRowVersion();
        b.Property(i => i.ProductName).HasMaxLength(120);
        b.Property(i => i.UnitPrice).HasPrecision(12, 2);
        b.Property(i => i.UnitCost).HasPrecision(14, 2);
        b.Property(i => i.Notes).HasMaxLength(200);
        b.Property(i => i.CancelReason).HasMaxLength(200);
        b.Property(i => i.Station).HasConversion<string>().HasMaxLength(20);
        b.Property(i => i.Status).HasConversion<string>().HasMaxLength(20);
        b.HasOne<Product>().WithMany().HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(i => new { i.TenantId, i.OrderId });
        b.HasIndex(i => new { i.TenantId, i.TicketId });
    }
}

internal sealed class KitchenTicketConfiguration : IEntityTypeConfiguration<KitchenTicket>
{
    public void Configure(EntityTypeBuilder<KitchenTicket> b)
    {
        b.ToTable("kitchen_tickets");
        b.HasAppId();
        b.Property(t => t.Station).HasConversion<string>().HasMaxLength(20);
        b.HasMany(t => t.Items).WithOne().HasForeignKey(i => i.TicketId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(t => new { t.TenantId, t.Number }).IsUnique();
        b.HasIndex(t => new { t.TenantId, t.Station, t.SentAt });
    }
}

internal sealed class TicketCounterConfiguration : IEntityTypeConfiguration<TicketCounter>
{
    public void Configure(EntityTypeBuilder<TicketCounter> b)
    {
        b.ToTable("ticket_counters");
        b.HasKey(c => c.TenantId);
        b.Property(c => c.TenantId).ValueGeneratedNever();
    }
}
