using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Persistence;

internal sealed class TicketNumbers(AppDbContext db, ITenantProvider tenant) : ITicketNumbers
{
    public async Task<int> ReserveAsync(int count, CancellationToken ct)
    {
        var tenantId = tenant.TenantId ?? throw new InvalidOperationException("No hay un restaurante resuelto.");
        // Atómico: dos envíos simultáneos nunca reciben el mismo número.
        var last = await db.Database.SqlQuery<int>($"""
            INSERT INTO ticket_counters (tenant_id, value) VALUES ({tenantId}, {count})
            ON CONFLICT (tenant_id) DO UPDATE SET value = ticket_counters.value + {count}
            RETURNING value AS "Value"
            """).ToListAsync(ct);
        return last.Single() - count + 1;
    }
}

internal sealed class InventoryStore(AppDbContext db) : IInventoryStore
{
    public Task<List<InventoryItem>> LockAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var keys = ids.ToArray();
        return db.InventoryItems
            .FromSql($"SELECT * FROM inventory_items WHERE id = ANY({keys}) ORDER BY id FOR UPDATE").ToListAsync(ct);
    }
}

internal sealed class Sequences(AppDbContext db, ITenantProvider tenant) : ISequences
{
    public async Task<int> NextAsync(string name, CancellationToken ct)
    {
        var tenantId = tenant.TenantId ?? throw new InvalidOperationException("No hay un restaurante resuelto.");
        var value = await db.Database.SqlQuery<int>($"""
            INSERT INTO sequences (tenant_id, name, value) VALUES ({tenantId}, {name}, 1)
            ON CONFLICT (tenant_id, name) DO UPDATE SET value = sequences.value + 1
            RETURNING value AS "Value"
            """).ToListAsync(ct);
        return value.Single();
    }
}

internal sealed class TenantDirectory(AppDbContext db, IMemoryCache cache) : ITenantDirectory
{
    public async Task<TenantInfo?> FindAsync(string slug, CancellationToken ct)
    {
        var key = $"tenant:{slug}";
        if (cache.TryGetValue(key, out TenantInfo? cached)) return cached;
        var found = await db.Tenants.AsNoTracking().Where(t => t.Slug == slug)
            .Select(t => new TenantInfo(t.Id, t.Slug, t.Name, t.IsActive)).FirstOrDefaultAsync(ct);
        // Solo se guardan aciertos: un restaurante recién creado debe aparecer de inmediato.
        if (found is not null) cache.Set(key, found, TimeSpan.FromMinutes(1));
        return found;
    }
}
