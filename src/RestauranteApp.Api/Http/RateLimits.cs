using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace RestauranteApp.Api.Http;

internal static class RateLimits
{
    public const string Login = "login";
    public const string Register = "registro";

    public static IServiceCollection AddAppRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var loginPerMinute = configuration.GetValue("RateLimits:LoginPerMinute", 20);
        var registerPerHour = configuration.GetValue("RateLimits:RegisterPerHour", 20);
        var requestsPerMinute = configuration.GetValue("RateLimits:RequestsPerMinute", 600);

        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // General: por restaurante y usuario, para que uno no agote la capacidad de los demás.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
                http.Request.Path.StartsWithSegments("/health")
                    ? RateLimitPartition.GetNoLimiter("health")
                    : Window(http.User.FindFirst("sub")?.Value ?? Ip(http), requestsPerMinute, TimeSpan.FromMinutes(1)));
            options.AddPolicy(Login, http => Window("login:" + Ip(http), loginPerMinute, TimeSpan.FromMinutes(1)));
            // El registro es global: cambiar de IP no permite llenar la base de datos.
            options.AddPolicy(Register, _ => Window("registro", registerPerHour, TimeSpan.FromHours(1)));
        });
    }

    private static string Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "desconocida";

    private static RateLimitPartition<string> Window(string key, int limit, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit, Window = window
        });
}
