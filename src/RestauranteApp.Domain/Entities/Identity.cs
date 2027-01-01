using RestauranteApp.Domain.Common;

namespace RestauranteApp.Domain.Entities;

public enum UserRole { Admin, Cajero, Mesero, Cocina }

/// <summary>Un restaurante cliente del SaaS. Es la única tabla sin tenant_id.</summary>
public sealed class Tenant : Entity
{
    public required string Name { get; set; }
    public required string Slug { get; init; }
    public bool IsActive { get; set; } = true;
    public TenantSettings Settings { get; set; } = new();
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Configuración dinámica del restaurante, guardada como jsonb.</summary>
public sealed class TenantSettings
{
    public string Currency { get; set; } = "COP";
    public string TimeZone { get; set; } = "America/Bogota";
    public int KitchenWarningMinutes { get; set; } = 8;
    public int KitchenLateMinutes { get; set; } = 15;
}

public sealed class User : TenantEntity
{
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    public required string Name { get; set; }
    public required string Email { get; init; }
    public string PasswordHash { get; set; } = "";
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public int FailedLogins { get; private set; }
    public DateTimeOffset? LockedUntil { get; private set; }
    public DateTimeOffset CreatedAt { get; init; }

    public bool IsLocked(DateTimeOffset now) => LockedUntil > now;

    public void RegisterFailedLogin(DateTimeOffset now)
    {
        FailedLogins++;
        if (FailedLogins < MaxFailedLogins) return;
        LockedUntil = now + LockDuration;
        FailedLogins = 0;
    }

    public void RegisterSuccessfulLogin()
    {
        FailedLogins = 0;
        LockedUntil = null;
    }
}

/// <summary>Solo se guarda el hash. Cada uso rota el token; reutilizar uno viejo revoca la familia.</summary>
public sealed class RefreshToken : TenantEntity
{
    public Guid UserId { get; init; }
    public User? User { get; init; }
    public Guid FamilyId { get; init; }
    public required string TokenHash { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? RevokedAt { get; set; }
}
