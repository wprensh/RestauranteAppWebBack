using RestauranteApp.Api.Http;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Application.Features.Auth;
using RestauranteApp.Domain.Common;

namespace RestauranteApp.Api.Endpoints;

public sealed record SessionResponse(
    string AccessToken, DateTimeOffset ExpiresAt, SessionUser User, string TenantSlug, string TenantName);

internal static class AuthEndpoints
{
    private const string CookieName = "rt";

    public static void MapAuth(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/auth").WithTags("Auth").AllowAnonymous();

        group.MapPost("/register", async (RegisterRestaurant body, IDispatcher d, HttpContext http, CancellationToken ct) =>
            Respond(http, await d.Send(body, ct))).RequireRateLimiting(RateLimits.Register);

        group.MapPost("/login", async (Login body, IDispatcher d, HttpContext http, CancellationToken ct) =>
            Respond(http, await d.Send(body, ct))).RequireRateLimiting(RateLimits.Login);

        group.MapPost("/refresh", async (IDispatcher d, HttpContext http, CancellationToken ct) =>
            Respond(http, await d.Send(new RefreshSession(http.Request.Cookies[CookieName] ?? ""), ct)))
            .RequireRateLimiting(RateLimits.Login);

        group.MapPost("/logout", async (IDispatcher d, HttpContext http, CancellationToken ct) =>
        {
            var result = await d.Send(new Logout(http.Request.Cookies[CookieName] ?? ""), ct);
            http.Response.Cookies.Delete(CookieName, Options(http, null));
            return result.ToHttp();
        });
    }

    private static IResult Respond(HttpContext http, Result<Session> result)
    {
        if (!result.IsSuccess) return result.Error!.ToProblem();
        var s = result.Value;
        http.Response.Cookies.Append(CookieName, s.RefreshToken, Options(http, s.RefreshExpiresAt));
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new SessionResponse(s.Access.Value, s.Access.ExpiresAt, s.User, s.TenantSlug, s.TenantName));
    }

    private static CookieOptions Options(HttpContext http, DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = !http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment(),
        SameSite = SameSiteMode.Strict,
        Path = "/api/v1/auth",
        Expires = expires
    };
}
