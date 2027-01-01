using System.Security.Claims;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Common;
using RestauranteApp.Infrastructure.Auth;

namespace RestauranteApp.Api.Http;

/// <summary>
/// Resuelve el restaurante de la petición. Con sesión manda el JWT: si la cabecera o el subdominio piden otro,
/// se rechaza. Sin sesión (login, registro) se usa la cabecera X-Tenant-ID o el subdominio.
/// </summary>
internal sealed class TenantMiddleware(RequestDelegate next, IConfiguration configuration)
{
    public const string Header = "X-Tenant-ID";
    private readonly string? _baseDomain = configuration["Tenancy:BaseDomain"];

    public async Task InvokeAsync(HttpContext context, ITenantProvider tenant, ITenantDirectory directory)
    {
        var requested = Requested(context.Request);
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var slug = context.User.FindFirstValue(AppClaims.TenantSlug);
            if (slug is null || !Guid.TryParse(context.User.FindFirstValue(AppClaims.TenantId), out var id)
                || (requested is not null && requested != slug))
            {
                await Reject(context);
                return;
            }
            // La conexión necesita el restaurante antes de cualquier consulta.
            tenant.Set(id, slug);
            if (await directory.FindAsync(slug, context.RequestAborted) is not { IsActive: true } info || info.Id != id)
            {
                await Reject(context);
                return;
            }
        }
        else if (requested is not null
                 && await directory.FindAsync(requested, context.RequestAborted) is { IsActive: true } info)
        {
            tenant.Set(info.Id, info.Slug);
        }
        await next(context);
    }

    private static Task Reject(HttpContext context) =>
        Error.Forbidden("Tu sesión no pertenece a este restaurante.").ToProblem().ExecuteAsync(context);

    private string? Requested(HttpRequest request)
    {
        if (request.Headers[Header].ToString().Trim().ToLowerInvariant() is { Length: > 0 and <= 40 } header)
            return header;
        var host = request.Host.Host.ToLowerInvariant();
        return _baseDomain is { Length: > 0 } && host.EndsWith("." + _baseDomain, StringComparison.Ordinal)
            ? host[..^(_baseDomain.Length + 1)]
            : null;
    }
}
