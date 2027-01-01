using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Infrastructure.Auth;

namespace RestauranteApp.Infrastructure.Realtime;

/// <summary>Cada conexión entra solo al grupo de su restaurante, tomado del JWT y nunca del cliente.</summary>
[Authorize]
public sealed class RestaurantHub : Hub
{
    internal static string Group(string tenantId) => $"tenant:{tenantId}";

    public override async Task OnConnectedAsync()
    {
        var tenantId = Context.User?.FindFirst(AppClaims.TenantId)?.Value;
        if (tenantId is null)
        {
            Context.Abort();
            return;
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(tenantId), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}

internal sealed class RealtimeNotifier(
    IHubContext<RestaurantHub> hub, ITenantProvider tenant, ILogger<RealtimeNotifier> logger) : IRealtimeNotifier
{
    public Task OrdersChangedAsync(CancellationToken ct) => SendAsync("ordersChanged", ct);
    public Task MenuChangedAsync(CancellationToken ct) => SendAsync("menuChanged", ct);

    private async Task SendAsync(string message, CancellationToken ct)
    {
        if (tenant.TenantId is not { } id) return;
        try
        {
            await hub.Clients.Group(RestaurantHub.Group(id.ToString())).SendAsync(message, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Los datos ya están guardados: un aviso perdido no debe convertir la operación en error.
            logger.LogWarning(ex, "No se pudo enviar el aviso {Message}", message);
        }
    }
}
