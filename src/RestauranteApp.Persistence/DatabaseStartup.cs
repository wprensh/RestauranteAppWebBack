using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace RestauranteApp.Persistence;

public static class DatabaseStartup
{
    /// <summary>
    /// Aplica migraciones con la conexión del dueño y comprueba que la conexión normal esté sujeta a RLS.
    /// Si el rol pudiera saltarse RLS, la API no arranca: perdería la segunda barrera entre restaurantes.
    /// </summary>
    public static async Task PrepareDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Database");

        if (configuration.GetConnectionString("Migrations") is { Length: > 0 } owner)
        {
            var options = new DbContextOptionsBuilder<AppDbContext>();
            DependencyInjection.Configure(options, owner);
            await using var db = new AppDbContext(options.Options, new NoTenant());
            await db.Database.MigrateAsync(ct);
            logger.LogInformation("Migraciones al día.");
        }

        await using var connection = new NpgsqlConnection(configuration.GetConnectionString("Default"));
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT r.rolsuper OR r.rolbypassrls OR EXISTS (
                SELECT 1 FROM pg_class c WHERE c.relname = 'orders' AND pg_has_role(current_user, c.relowner, 'USAGE'))
            FROM pg_roles r WHERE r.rolname = current_user
            """, connection);
        if (await command.ExecuteScalarAsync(ct) is not false)
            throw new InvalidOperationException(
                "El rol de ConnectionStrings:Default puede saltarse Row-Level Security. Usa un rol sin privilegios.");
    }
}
