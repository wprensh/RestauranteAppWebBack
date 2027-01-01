using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using RestauranteApp.Application.Abstractions;

namespace RestauranteApp.Persistence;

/// <summary>
/// Fija app.tenant_id cada vez que se abre una conexión. Las políticas RLS de PostgreSQL lo leen, así que
/// incluso una consulta que olvide el filtro de EF Core solo ve los datos del restaurante actual.
/// Npgsql limpia la variable al devolver la conexión al pool. No usar el pooler de Neon (PgBouncer):
/// en modo transacción no conserva variables de sesión.
/// </summary>
internal sealed class TenantConnectionInterceptor(ITenantProvider tenant) : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = Create(connection);
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var command = Create(connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private DbCommand Create(DbConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandText = "SELECT set_config('app.tenant_id', @tenant, false)";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "tenant";
        parameter.Value = tenant.TenantId?.ToString() ?? "";
        command.Parameters.Add(parameter);
        return command;
    }
}
