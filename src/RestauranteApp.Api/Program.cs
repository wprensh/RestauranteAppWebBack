using System.Text.Json.Serialization;
using Asp.Versioning;
using Microsoft.AspNetCore.HttpOverrides;
using RestauranteApp.Api.Endpoints;
using RestauranteApp.Api.Http;
using RestauranteApp.Application;
using RestauranteApp.Infrastructure;
using RestauranteApp.Infrastructure.Realtime;
using RestauranteApp.Persistence;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

services.AddApplication();
services.AddPersistence(builder.Configuration);
services.AddInfrastructure(builder.Configuration);
services.AddAppRateLimits(builder.Configuration);
services.AddProblemDetails();
services.AddExceptionHandler<DatabaseExceptionHandler>();
services.AddOpenApi();
services.AddApiVersioning(o =>
{
    o.DefaultApiVersion = new ApiVersion(1, 0);
    o.ApiVersionReader = new UrlSegmentApiVersionReader();
});
services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false)));
services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = builder.Configuration.GetValue<int?>("Proxy:ForwardLimit") ?? 2;
    // Render no publica las IP de sus proxies; el servicio solo es accesible a través de ellos.
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

var origins = (builder.Configuration["Cors:Origins"] ?? "")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();
await app.Services.PrepareDatabaseAsync();

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseMiddleware<TenantMiddleware>();
app.UseAuthorization();

if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

var versions = app.NewApiVersionSet().HasApiVersion(new ApiVersion(1, 0)).Build();
var api = app.MapGroup("/api/v{version:apiVersion}").WithApiVersionSet(versions);
api.MapAuth();
api.MapApp();
app.MapHub<RestaurantHub>("/hubs/restaurant");

app.Run();

public partial class Program;
