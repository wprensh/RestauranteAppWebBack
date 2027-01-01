using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Entities;
using RestauranteApp.Infrastructure.Auth;
using RestauranteApp.Infrastructure.Realtime;

namespace RestauranteApp.Infrastructure;

public static class Policies
{
    public const string Admin = "admin";
    public const string Service = "servicio";
    public const string Cash = "caja";
    public const string Kitchen = "cocina";
    public const string Availability = "disponibilidad";
    public const string Waste = "merma";
}

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var jwt = configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
        if (jwt.SigningKey.Length < 32)
            throw new InvalidOperationException("Jwt:SigningKey debe tener al menos 32 caracteres.");
        services.Configure<JwtOptions>(configuration.GetSection("Jwt"));

        services.AddSingleton(TimeProvider.System);
        services.AddHttpContextAccessor();
        services.AddScoped<ITenantProvider, TenantProvider>();
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddSingleton<IPasswordService, PasswordService>();
        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<IRealtimeNotifier, RealtimeNotifier>();
        services.AddSignalR();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = jwt.Issuer, ValidAudience = jwt.Audience, IssuerSigningKey = jwt.Key(),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ClockSkew = TimeSpan.FromSeconds(30), NameClaimType = "name", RoleClaimType = AppClaims.Role
            };
            options.Events = new JwtBearerEvents
            {
                // WebSocket no permite cabeceras: SignalR envía el token en la URL, solo para /hubs.
                OnMessageReceived = context =>
                {
                    if (context.HttpContext.Request.Path.StartsWithSegments("/hubs")
                        && context.Request.Query["access_token"].ToString() is { Length: > 0 } token)
                        context.Token = token;
                    return Task.CompletedTask;
                }
            };
        });
        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Admin, Roles(UserRole.Admin))
            .AddPolicy(Policies.Service, Roles(UserRole.Admin, UserRole.Cajero, UserRole.Mesero))
            .AddPolicy(Policies.Cash, Roles(UserRole.Admin, UserRole.Cajero))
            .AddPolicy(Policies.Kitchen, Roles(UserRole.Admin, UserRole.Cocina))
            .AddPolicy(Policies.Waste, Roles(UserRole.Admin, UserRole.Cocina))
            .AddPolicy(Policies.Availability, Roles(UserRole.Admin, UserRole.Cajero, UserRole.Cocina));
        return services;
    }

    private static Action<Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder> Roles(params UserRole[] roles) =>
        policy => policy.RequireAuthenticatedUser().RequireRole(roles.Select(r => r.ToString()));
}
