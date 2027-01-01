using FluentValidation;
using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features.Floor;

public sealed record TableOrderDto(
    Guid Id, OrderStatus Status, Guid WaiterId, string WaiterName, int Guests,
    DateTimeOffset OpenedAt, decimal Total, int ReadyItems);
public sealed record TableDto(Guid Id, int Number, int Seats, TableOrderDto? Order);
public sealed record ZoneDto(Guid Id, string Name, int SortOrder, List<TableDto> Tables);

public sealed record GetFloor : IRequest<List<ZoneDto>>;
public sealed record SaveZone(Guid? Id, string Name, int SortOrder) : IRequest<Guid>;
public sealed record SaveTable(Guid? Id, Guid ZoneId, int Number, int Seats) : IRequest<Guid>;
public sealed record ArchiveTable(Guid Id) : IRequest<Unit>;

internal sealed class SaveZoneValidator : AbstractValidator<SaveZone>
{
    public SaveZoneValidator() =>
        RuleFor(x => x.Name).NotEmpty().WithMessage("Escribe el nombre.").MaximumLength(80);
}

internal sealed class SaveTableValidator : AbstractValidator<SaveTable>
{
    public SaveTableValidator()
    {
        RuleFor(x => x.Number).InclusiveBetween(1, 999).WithMessage("Usa un número de 1 a 999.");
        RuleFor(x => x.Seats).InclusiveBetween(1, 30).WithMessage("Usa de 1 a 30 puestos.");
    }
}

internal sealed class GetFloorHandler(IAppDbContext db) : IRequestHandler<GetFloor, List<ZoneDto>>
{
    public async Task<Result<List<ZoneDto>>> Handle(GetFloor request, CancellationToken ct)
    {
        // Dos consultas proyectadas, sin N+1: las mesas y las cuentas abiertas.
        var zones = await db.Zones.AsNoTracking().OrderBy(z => z.SortOrder).ThenBy(z => z.Name)
            .Select(z => new
            {
                z.Id, z.Name, z.SortOrder,
                Tables = z.Tables.Where(t => !t.IsArchived).OrderBy(t => t.Number)
                    .Select(t => new { t.Id, t.Number, t.Seats }).ToList()
            }).ToListAsync(ct);
        var orders = await db.Orders.AsNoTracking().Where(o => o.ClosedAt == null)
            .Select(o => new
            {
                o.TableId,
                Order = new TableOrderDto(o.Id, o.Status, o.WaiterId, o.Waiter!.Name, o.Guests, o.OpenedAt,
                    o.Items.Where(i => i.Status != ItemStatus.Anulado).Sum(i => i.UnitPrice * i.Quantity),
                    o.Items.Count(i => i.Status == ItemStatus.Listo))
            }).ToDictionaryAsync(o => o.TableId, o => o.Order, ct);

        return zones.Select(z => new ZoneDto(z.Id, z.Name, z.SortOrder,
            z.Tables.Select(t => new TableDto(t.Id, t.Number, t.Seats, orders.GetValueOrDefault(t.Id))).ToList()))
            .ToList();
    }
}

internal sealed class SaveZoneHandler(IAppDbContext db, IRealtimeNotifier notifier) : IRequestHandler<SaveZone, Guid>
{
    public async Task<Result<Guid>> Handle(SaveZone request, CancellationToken ct)
    {
        var zone = request.Id is null
            ? new Zone { Name = "" }
            : await db.Zones.FirstOrDefaultAsync(z => z.Id == request.Id, ct);
        if (zone is null) return Error.NotFound("La zona");
        zone.Name = request.Name.Trim();
        zone.SortOrder = request.SortOrder;
        if (request.Id is null) db.Zones.Add(zone);
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return zone.Id;
    }
}

internal sealed class SaveTableHandler(IAppDbContext db, IRealtimeNotifier notifier) : IRequestHandler<SaveTable, Guid>
{
    public async Task<Result<Guid>> Handle(SaveTable request, CancellationToken ct)
    {
        if (!await db.Zones.AnyAsync(z => z.Id == request.ZoneId, ct)) return Error.NotFound("La zona");
        if (await db.Tables.AnyAsync(t => t.Number == request.Number && !t.IsArchived && t.Id != request.Id, ct))
            return Error.Conflict("mesa_repetida", $"Ya existe la mesa {request.Number}.");
        var table = request.Id is null
            ? new DiningTable()
            : await db.Tables.FirstOrDefaultAsync(t => t.Id == request.Id && !t.IsArchived, ct);
        if (table is null) return Error.NotFound("La mesa");
        table.ZoneId = request.ZoneId;
        table.Number = request.Number;
        table.Seats = request.Seats;
        if (request.Id is null) db.Tables.Add(table);
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return table.Id;
    }
}

internal sealed class ArchiveTableHandler(IAppDbContext db, IRealtimeNotifier notifier)
    : IRequestHandler<ArchiveTable, Unit>
{
    public async Task<Result<Unit>> Handle(ArchiveTable request, CancellationToken ct)
    {
        var table = await db.Tables.FirstOrDefaultAsync(t => t.Id == request.Id && !t.IsArchived, ct);
        if (table is null) return Error.NotFound("La mesa");
        if (await db.Orders.AnyAsync(o => o.TableId == table.Id && o.ClosedAt == null, ct))
            return Error.Conflict("mesa_ocupada", "La mesa tiene una cuenta abierta.");
        table.IsArchived = true;
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return Unit.Value;
    }
}
