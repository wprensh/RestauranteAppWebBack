using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Infrastructure.Auth;

public static class AppClaims
{
    public const string Role = "role";
    public const string TenantId = "tid";
    public const string TenantSlug = "tslug";
}

public sealed class JwtOptions
{
    public string Issuer { get; set; } = "restaurante-app";
    public string Audience { get; set; } = "restaurante-app";
    public string SigningKey { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public SymmetricSecurityKey Key() => new(Encoding.UTF8.GetBytes(SigningKey));
}

internal sealed class TenantProvider : ITenantProvider
{
    public Guid? TenantId { get; private set; }
    public string? Slug { get; private set; }

    public void Set(Guid tenantId, string slug)
    {
        if (TenantId is not null && TenantId != tenantId)
            throw new InvalidOperationException("El restaurante de la petición no puede cambiar.");
        TenantId = tenantId;
        Slug = slug;
    }
}

internal sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal Principal =>
        accessor.HttpContext?.User ?? throw new InvalidOperationException("No hay una petición activa.");

    public Guid Id => Guid.Parse(Principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? throw new InvalidOperationException("La petición no está autenticada."));
    public UserRole Role => Enum.Parse<UserRole>(Principal.FindFirstValue(AppClaims.Role)
        ?? throw new InvalidOperationException("La petición no está autenticada."));
}

internal sealed class PasswordService : IPasswordService
{
    private static readonly object Subject = new();
    private readonly PasswordHasher<object> _hasher = new();

    public string Hash(string password) => _hasher.HashPassword(Subject, password);
    public bool Verify(string hash, string password) =>
        _hasher.VerifyHashedPassword(Subject, hash, password) != PasswordVerificationResult.Failed;
}

internal sealed class TokenService(IOptions<JwtOptions> options, ITenantProvider tenant, TimeProvider clock) : ITokenService
{
    public AccessToken CreateAccessToken(User user, string tenantSlug)
    {
        var jwt = options.Value;
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(jwt.AccessTokenMinutes);
        var tenantId = tenant.TenantId ?? throw new InvalidOperationException("No hay un restaurante resuelto.");
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer, Audience = jwt.Audience,
            IssuedAt = now.UtcDateTime, NotBefore = now.UtcDateTime, Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(jwt.Key(), SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = user.Id.ToString(),
                [JwtRegisteredClaimNames.Name] = user.Name,
                [AppClaims.Role] = user.Role.ToString(),
                [AppClaims.TenantId] = tenantId.ToString(),
                [AppClaims.TenantSlug] = tenantSlug
            }
        });
        return new AccessToken(token, expires);
    }

    public string NewRefreshToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(48));
    public string HashRefreshToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
