using System.Reflection;
using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, ITenantProvider tenant)
    : DbContext(options), IAppDbContext
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Zone> Zones => Set<Zone>();
    public DbSet<DiningTable> Tables => Set<DiningTable>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<KitchenTicket> KitchenTickets => Set<KitchenTicket>();
    public DbSet<CashShift> CashShifts => Set<CashShift>();
    public DbSet<CashMovement> CashMovements => Set<CashMovement>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<InventoryItem> InventoryItems => Set<InventoryItem>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Purchase> Purchases => Set<Purchase>();
    public DbSet<RecipeLine> RecipeLines => Set<RecipeLine>();

    public async Task<Result<T>> InTransactionAsync<T>(Func<Task<Result<T>>> work, CancellationToken ct)
    {
        await using var transaction = await Database.BeginTransactionAsync(ct);
        var result = await work();
        if (result.IsSuccess) await transaction.CommitAsync(ct);
        return result;
    }

    // EF lo evalúa en cada consulta. Sin restaurante resuelto no coincide con ninguna fila.
    private Guid CurrentTenantId => tenant.TenantId ?? Guid.Empty;

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        var filter = typeof(AppDbContext).GetMethod(
            nameof(ApplyTenantFilter), BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var type in model.Model.GetEntityTypes().Select(e => e.ClrType)
                     .Where(t => typeof(IMustHaveTenant).IsAssignableFrom(t)).ToList())
            filter.MakeGenericMethod(type).Invoke(this, [model]);
    }

    private void ApplyTenantFilter<T>(ModelBuilder model) where T : class, IMustHaveTenant
    {
        model.Entity<T>().HasQueryFilter(e => e.TenantId == CurrentTenantId);
        model.Entity<T>().HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Restrict);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampTenant();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        StampTenant();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    private void StampTenant()
    {
        foreach (var entry in ChangeTracker.Entries<IMustHaveTenant>()
                     .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            var current = tenant.TenantId
                ?? throw new InvalidOperationException("No hay un restaurante resuelto para guardar datos.");
            if (entry.State == EntityState.Added && entry.Entity.TenantId == Guid.Empty)
                entry.Entity.TenantId = current;
            if (entry.Entity.TenantId != current
                || (entry.State != EntityState.Added
                    && entry.Property(nameof(IMustHaveTenant.TenantId)).OriginalValue is Guid original
                    && original != current))
                throw new InvalidOperationException("Se intentó guardar datos de otro restaurante.");
        }
    }
}
