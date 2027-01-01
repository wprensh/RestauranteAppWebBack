using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RestauranteApp.Application.Abstractions;

namespace RestauranteApp.Persistence;

public static class DependencyInjection
{
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMemoryCache();
        services.AddScoped<TenantConnectionInterceptor>();
        services.AddDbContext<AppDbContext>((provider, options) =>
        {
            Configure(options, configuration.GetConnectionString("Default")
                ?? throw new InvalidOperationException("Falta ConnectionStrings:Default."));
            options.AddInterceptors(provider.GetRequiredService<TenantConnectionInterceptor>());
        });
        services.AddScoped<IAppDbContext>(p => p.GetRequiredService<AppDbContext>());
        services.AddScoped<ITicketNumbers, TicketNumbers>();
        services.AddScoped<ISequences, Sequences>();
        services.AddScoped<IInventoryStore, InventoryStore>();
        services.AddScoped<ITenantDirectory, TenantDirectory>();
        return services;
    }

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString, o => o.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery))
            .UseSnakeCaseNamingConvention();
}

internal sealed class NoTenant : ITenantProvider
{
    public Guid? TenantId => null;
    public string? Slug => null;
    public void Set(Guid tenantId, string slug) =>
        throw new NotSupportedException("Este contexto solo aplica migraciones.");
}

/// <summary>Usado por `dotnet ef`. No necesita una base de datos real para generar migraciones.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.Configure(options,
            Environment.GetEnvironmentVariable("ConnectionStrings__Migrations") ?? "Host=localhost;Database=restaurante");
        return new AppDbContext(options.Options, new NoTenant());
    }
}
