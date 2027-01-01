using Microsoft.EntityFrameworkCore;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Abstractions;

/// <summary>Restaurante de la petición actual. Lo resuelve el middleware de la API.</summary>
public interface ITenantProvider
{
    Guid? TenantId { get; }
    string? Slug { get; }
    void Set(Guid tenantId, string slug);
}

public sealed record TenantInfo(Guid Id, string Slug, string Name, bool IsActive);

public interface ITenantDirectory
{
    Task<TenantInfo?> FindAsync(string slug, CancellationToken ct);
}

public interface ICurrentUser
{
    Guid Id { get; }
    UserRole Role { get; }
}

public interface IAppDbContext
{
    DbSet<Tenant> Tenants { get; }
    DbSet<User> Users { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<Category> Categories { get; }
    DbSet<Product> Products { get; }
    DbSet<Zone> Zones { get; }
    DbSet<DiningTable> Tables { get; }
    DbSet<Order> Orders { get; }
    DbSet<OrderItem> OrderItems { get; }
    DbSet<KitchenTicket> KitchenTickets { get; }
    DbSet<CashShift> CashShifts { get; }
    DbSet<CashMovement> CashMovements { get; }
    DbSet<Payment> Payments { get; }
    DbSet<Refund> Refunds { get; }
    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public interface ITicketNumbers
{
    /// <summary>Reserva <paramref name="count"/> números consecutivos y devuelve el primero.</summary>
    Task<int> ReserveAsync(int count, CancellationToken ct);
}

public interface ISequences
{
    public const string Receipt = "recibo";
    public const string Shift = "turno";

    /// <summary>Siguiente número. Si la operación falla después, el número queda sin usar.</summary>
    Task<int> NextAsync(string name, CancellationToken ct);
}

public interface IPasswordService
{
    string Hash(string password);
    bool Verify(string hash, string password);
}

public sealed record AccessToken(string Value, DateTimeOffset ExpiresAt);

public interface ITokenService
{
    AccessToken CreateAccessToken(User user, string tenantSlug);
    string NewRefreshToken();
    string HashRefreshToken(string token);
}

/// <summary>Avisos en tiempo real, siempre limitados al restaurante actual.</summary>
public interface IRealtimeNotifier
{
    Task OrdersChangedAsync(CancellationToken ct);
    Task MenuChangedAsync(CancellationToken ct);
}

public interface IRequest<TResponse>;

public interface IRequestHandler<in TRequest, TResponse> where TRequest : IRequest<TResponse>
{
    Task<Result<TResponse>> Handle(TRequest request, CancellationToken ct);
}

public interface IDispatcher
{
    Task<Result<TResponse>> Send<TResponse>(IRequest<TResponse> request, CancellationToken ct);
}
