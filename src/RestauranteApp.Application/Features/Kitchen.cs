using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features.Kitchen;

public sealed record TicketItemDto(Guid Id, string Name, int Quantity, string Notes, int? Seat, ItemStatus Status);
public sealed record TicketDto(
    Guid Id, int Number, int TableNumber, string WaiterName, Station Station, bool IsAddition,
    DateTimeOffset SentAt, List<TicketItemDto> Items);

public sealed record GetTickets(Station Station) : IRequest<List<TicketDto>>;
public sealed record SetTicketItemReady(Guid ItemId, bool Ready) : IRequest<Unit>;
public sealed record SetTicketReady(Guid TicketId) : IRequest<Unit>;

internal sealed class GetTicketsHandler(IAppDbContext db) : IRequestHandler<GetTickets, List<TicketDto>>
{
    public async Task<Result<List<TicketDto>>> Handle(GetTickets request, CancellationToken ct) =>
        // Una comanda sale de la pantalla cuando ya no tiene nada en cocina ni por entregar.
        await db.KitchenTickets.AsNoTracking()
            .Where(t => t.Station == request.Station && t.Order!.ClosedAt == null
                && t.Items.Any(i => i.Status == ItemStatus.EnCocina || i.Status == ItemStatus.Listo))
            .OrderBy(t => t.SentAt).ThenBy(t => t.Number)
            .Select(t => new TicketDto(t.Id, t.Number, t.Order!.Table!.Number, t.Order.Waiter!.Name, t.Station,
                t.IsAddition, t.SentAt,
                t.Items.OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
                    .Select(i => new TicketItemDto(i.Id, i.ProductName, i.Quantity, i.Notes, i.Seat, i.Status)).ToList()))
            .ToListAsync(ct);
}

internal sealed class SetTicketItemReadyHandler(IAppDbContext db, IRealtimeNotifier notifier)
    : IRequestHandler<SetTicketItemReady, Unit>
{
    public async Task<Result<Unit>> Handle(SetTicketItemReady request, CancellationToken ct)
    {
        var item = await db.OrderItems.FirstOrDefaultAsync(i => i.Id == request.ItemId && i.TicketId != null, ct);
        if (item is null) return Error.NotFound("El producto de la comanda");
        var result = item.SetReady(request.Ready);
        if (!result.IsSuccess) return result;
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return result;
    }
}

internal sealed class SetTicketReadyHandler(IAppDbContext db, IRealtimeNotifier notifier)
    : IRequestHandler<SetTicketReady, Unit>
{
    public async Task<Result<Unit>> Handle(SetTicketReady request, CancellationToken ct)
    {
        var items = await db.OrderItems
            .Where(i => i.TicketId == request.TicketId && i.Status == ItemStatus.EnCocina).ToListAsync(ct);
        if (items.Count == 0) return Error.Conflict("nada_pendiente", "La comanda no tiene productos pendientes.");
        foreach (var item in items) item.SetReady(true);
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return Unit.Value;
    }
}
