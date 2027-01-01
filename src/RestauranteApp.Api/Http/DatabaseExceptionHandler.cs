using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RestauranteApp.Domain.Common;

namespace RestauranteApp.Api.Http;

/// <summary>Choques entre peticiones simultáneas: el índice único o xmin los detecta y se responde 409.</summary>
internal sealed class DatabaseExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var isConflict = exception is DbUpdateConcurrencyException
            || exception is DbUpdateException
            {
                InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }
            };
        if (!isConflict) return false;
        await Error.Conflict("cambio_simultaneo", "Otra persona hizo un cambio al mismo tiempo. Actualiza e intenta de nuevo.")
            .ToProblem().ExecuteAsync(context);
        return true;
    }
}
