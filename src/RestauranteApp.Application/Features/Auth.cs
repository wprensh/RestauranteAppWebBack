using FluentValidation;
using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features.Auth;

public sealed record SessionUser(Guid Id, string Name, string Email, UserRole Role);

/// <summary>El refresh token viaja aparte: la API lo pone en una cookie HttpOnly y nunca en el cuerpo.</summary>
public sealed record Session(
    AccessToken Access, string RefreshToken, DateTimeOffset RefreshExpiresAt,
    SessionUser User, string TenantSlug, string TenantName);

public sealed record RegisterRestaurant(
    string RestaurantName, string Slug, string AdminName, string Email, string Password, bool LoadSample)
    : IRequest<Session>;

public sealed record Login(string Email, string Password) : IRequest<Session>;
public sealed record RefreshSession(string Token) : IRequest<Session>;
public sealed record Logout(string Token) : IRequest<Unit>;

internal static class PasswordRules
{
    public static IRuleBuilderOptions<T, string> StrongPassword<T>(this IRuleBuilder<T, string> rule) => rule
        .NotEmpty().WithMessage("Escribe una contraseña.")
        .MinimumLength(10).WithMessage("Usa al menos 10 caracteres.")
        .MaximumLength(128).WithMessage("Usa máximo 128 caracteres.");
}

internal sealed class RegisterRestaurantValidator : AbstractValidator<RegisterRestaurant>
{
    public RegisterRestaurantValidator()
    {
        RuleFor(x => x.RestaurantName).NotEmpty().WithMessage("Escribe el nombre.").MaximumLength(120);
        RuleFor(x => x.Slug).NotEmpty().WithMessage("Escribe el código.")
            .Matches("^[a-z0-9](?:[a-z0-9-]{1,38}[a-z0-9])$")
            .WithMessage("Usa de 3 a 40 letras minúsculas, números o guiones.");
        RuleFor(x => x.AdminName).NotEmpty().WithMessage("Escribe tu nombre.").MaximumLength(120);
        RuleFor(x => x.Email).NotEmpty().EmailAddress().WithMessage("Escribe un correo válido.").MaximumLength(200);
        RuleFor(x => x.Password).StrongPassword();
    }
}

internal sealed class LoginValidator : AbstractValidator<Login>
{
    public LoginValidator()
    {
        RuleFor(x => x.Email).NotEmpty().WithMessage("Escribe tu correo.");
        RuleFor(x => x.Password).NotEmpty().WithMessage("Escribe tu contraseña.").MaximumLength(128);
    }
}

internal static class Sessions
{
    public static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(7);

    public static Session Issue(
        IAppDbContext db, ITokenService tokens, User user, string slug, string tenantName,
        Guid familyId, DateTimeOffset now)
    {
        var refresh = tokens.NewRefreshToken();
        var expires = now + RefreshLifetime;
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id, FamilyId = familyId, TokenHash = tokens.HashRefreshToken(refresh),
            CreatedAt = now, ExpiresAt = expires
        });
        return new Session(tokens.CreateAccessToken(user, slug), refresh, expires,
            new SessionUser(user.Id, user.Name, user.Email, user.Role), slug, tenantName);
    }
}

internal sealed class RegisterRestaurantHandler(
    IAppDbContext db, ITenantProvider tenant, IPasswordService passwords, ITokenService tokens, TimeProvider clock)
    : IRequestHandler<RegisterRestaurant, Session>
{
    public async Task<Result<Session>> Handle(RegisterRestaurant request, CancellationToken ct)
    {
        if (await db.Tenants.AnyAsync(t => t.Slug == request.Slug, ct))
            return Error.Conflict("codigo_en_uso", "Ese código de restaurante ya está en uso.");

        var now = clock.GetUtcNow();
        var restaurant = new Tenant { Name = request.RestaurantName.Trim(), Slug = request.Slug, CreatedAt = now };
        // Desde aquí la conexión y el sellado de tenant_id usan el restaurante nuevo.
        tenant.Set(restaurant.Id, restaurant.Slug);

        var admin = new User
        {
            Name = request.AdminName.Trim(), Email = request.Email.Trim().ToLowerInvariant(),
            Role = UserRole.Admin, CreatedAt = now
        };
        admin.PasswordHash = passwords.Hash(request.Password);
        db.Tenants.Add(restaurant);
        db.Users.Add(admin);
        if (request.LoadSample) SampleData.Add(db);
        var session = Sessions.Issue(db, tokens, admin, restaurant.Slug, restaurant.Name, Guid.CreateVersion7(), now);
        await db.SaveChangesAsync(ct);
        return session;
    }
}

internal sealed class LoginHandler(
    IAppDbContext db, ITenantProvider tenant, IPasswordService passwords, ITokenService tokens, TimeProvider clock)
    : IRequestHandler<Login, Session>
{
    // El mismo mensaje para todo: no revela si existe el restaurante o el correo.
    private static readonly Error Invalid = Error.Unauthorized("El restaurante, el correo o la contraseña no coinciden.");
    private static string? _decoyHash;

    public async Task<Result<Session>> Handle(Login request, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = tenant.TenantId is null ? null : await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
        if (user is null)
        {
            // Mismo costo de cómputo cuando el usuario no existe.
            passwords.Verify(_decoyHash ??= passwords.Hash(Guid.NewGuid().ToString()), request.Password);
            return Invalid;
        }

        var now = clock.GetUtcNow();
        if (user.IsLocked(now)) return Invalid;
        if (!passwords.Verify(user.PasswordHash, request.Password))
        {
            user.RegisterFailedLogin(now);
            await db.SaveChangesAsync(ct);
            return Invalid;
        }
        if (!user.IsActive) return Invalid;

        user.RegisterSuccessfulLogin();
        var name = await db.Tenants.Where(t => t.Id == tenant.TenantId).Select(t => t.Name).FirstAsync(ct);
        var session = Sessions.Issue(db, tokens, user, tenant.Slug!, name, Guid.CreateVersion7(), now);
        await db.SaveChangesAsync(ct);
        return session;
    }
}

internal sealed class RefreshSessionHandler(
    IAppDbContext db, ITenantProvider tenant, ITokenService tokens, TimeProvider clock)
    : IRequestHandler<RefreshSession, Session>
{
    private static readonly Error Expired = Error.Unauthorized("La sesión terminó. Ingresa de nuevo.");

    public async Task<Result<Session>> Handle(RefreshSession request, CancellationToken ct)
    {
        if (tenant.TenantId is null || request.Token.Length == 0) return Expired;
        var hash = tokens.HashRefreshToken(request.Token);
        var now = clock.GetUtcNow();
        var current = await db.RefreshTokens.Include(t => t.User).FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (current?.User is not { } user) return Expired;

        if (current.RevokedAt is not null)
        {
            // Un token ya rotado que reaparece indica robo: se cierra toda la familia.
            await db.RefreshTokens.Where(t => t.FamilyId == current.FamilyId && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
            return Expired;
        }
        if (current.ExpiresAt <= now || !user.IsActive) return Expired;

        current.RevokedAt = now;
        var name = await db.Tenants.Where(t => t.Id == tenant.TenantId).Select(t => t.Name).FirstAsync(ct);
        var session = Sessions.Issue(db, tokens, user, tenant.Slug!, name, current.FamilyId, now);
        await db.SaveChangesAsync(ct);
        return session;
    }
}

internal sealed class LogoutHandler(IAppDbContext db, ITenantProvider tenant, ITokenService tokens, TimeProvider clock)
    : IRequestHandler<Logout, Unit>
{
    public async Task<Result<Unit>> Handle(Logout request, CancellationToken ct)
    {
        if (tenant.TenantId is null || request.Token.Length == 0) return Unit.Value;
        var hash = tokens.HashRefreshToken(request.Token);
        var now = clock.GetUtcNow();
        var family = await db.RefreshTokens.Where(t => t.TokenHash == hash).Select(t => (Guid?)t.FamilyId)
            .FirstOrDefaultAsync(ct);
        if (family is not null)
            await db.RefreshTokens.Where(t => t.FamilyId == family && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        return Unit.Value;
    }
}
