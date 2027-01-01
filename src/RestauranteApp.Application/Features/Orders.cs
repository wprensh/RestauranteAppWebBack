using FluentValidation;
using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Application.Features.Inventory;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features.Orders;

public sealed record OrderItemDto(
    Guid Id, Guid ProductId, string Name, decimal UnitPrice, int Quantity, string Notes, int? Seat,
    Station Station, ItemStatus Status, string? CancelReason);
public sealed record OrderDto(
    Guid Id, Guid TableId, int TableNumber, Guid WaiterId, string WaiterName, int Guests, OrderStatus Status,
    DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, int? ReceiptNumber, decimal Total, decimal Paid,
    List<OrderItemDto> Items, List<PaymentDto> Payments);
public sealed record PaymentDto(
    Guid Id, PaymentMethod Method, decimal Amount, decimal Tip, decimal? Received, string Reference,
    decimal Refunded, DateTimeOffset CreatedAt);

public sealed record GetOrder(Guid Id) : IRequest<OrderDto>;
public sealed record OpenOrder(Guid TableId, int Guests) : IRequest<Guid>;
public sealed record AddOrderItem(Guid OrderId, Guid ProductId, int Quantity, string? Notes, int? Seat) : IRequest<Guid>;
public sealed record ChangeOrderItem(Guid OrderId, Guid ItemId, int Quantity, string? Notes) : IRequest<Unit>;
public sealed record RemoveOrderItem(Guid OrderId, Guid ItemId) : IRequest<Unit>;
public sealed record SendOrder(Guid OrderId) : IRequest<List<int>>;
public sealed record DeliverOrderItem(Guid OrderId, Guid ItemId) : IRequest<Unit>;
public sealed record CancelOrderItem(Guid OrderId, Guid ItemId, string Reason, bool Restock) : IRequest<Unit>;
public sealed record RequestBill(Guid OrderId) : IRequest<Unit>;
public sealed record CloseOrder(Guid OrderId) : IRequest<Unit>;

internal sealed class OpenOrderValidator : AbstractValidator<OpenOrder>
{
    public OpenOrderValidator() =>
        RuleFor(x => x.Guests).InclusiveBetween(1, 60).WithMessage("Indica cuántas personas son.");
}

internal sealed class AddOrderItemValidator : AbstractValidator<AddOrderItem>
{
    public AddOrderItemValidator()
    {
        RuleFor(x => x.Quantity).InclusiveBetween(1, 99).WithMessage("Usa una cantidad de 1 a 99.");
        RuleFor(x => x.Notes).MaximumLength(200).WithMessage("Usa máximo 200 caracteres.");
        RuleFor(x => x.Seat).GreaterThan(0).When(x => x.Seat is not null);
    }
}

internal sealed class ChangeOrderItemValidator : AbstractValidator<ChangeOrderItem>
{
    public ChangeOrderItemValidator()
    {
        RuleFor(x => x.Quantity).InclusiveBetween(1, 99).WithMessage("Usa una cantidad de 1 a 99.");
        RuleFor(x => x.Notes).MaximumLength(200).WithMessage("Usa máximo 200 caracteres.");
    }
}

internal sealed class CancelOrderItemValidator : AbstractValidator<CancelOrderItem>
{
    public CancelOrderItemValidator() =>
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Escribe el motivo.").MaximumLength(200);
}

/// <summary>Carga la cuenta y comprueba que el mesero solo toque las suyas.</summary>
internal sealed class OrderAccess(IAppDbContext db, ICurrentUser me)
{
    public async Task<Result<Order>> LoadAsync(Guid id, CancellationToken ct)
    {
        var order = await db.Orders.Include(o => o.Items).Include(o => o.Tickets)
            .FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return Error.NotFound("La cuenta");
        if (me.Role == UserRole.Mesero && order.WaiterId != me.Id)
            return Error.Forbidden("Esta mesa la atiende otra persona.");
        return order;
    }
}

internal sealed class GetOrderHandler(IAppDbContext db) : IRequestHandler<GetOrder, OrderDto>
{
    public async Task<Result<OrderDto>> Handle(GetOrder request, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().Where(o => o.Id == request.Id)
            .Select(o => new OrderDto(o.Id, o.TableId, o.Table!.Number, o.WaiterId, o.Waiter!.Name, o.Guests, o.Status,
                o.OpenedAt, o.ClosedAt, o.ReceiptNumber,
                o.Items.Where(i => i.Status != ItemStatus.Anulado).Sum(i => i.UnitPrice * i.Quantity), o.PaidAmount,
                o.Items.OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
                    .Select(i => new OrderItemDto(i.Id, i.ProductId, i.ProductName, i.UnitPrice, i.Quantity, i.Notes,
                        i.Seat, i.Station, i.Status, i.CancelReason)).ToList(),
                o.Payments.OrderBy(p => p.CreatedAt).Select(p => new PaymentDto(
                    p.Id, p.Method, p.Amount, p.Tip, p.Received, p.Reference, p.RefundedAmount, p.CreatedAt)).ToList()))
            .FirstOrDefaultAsync(ct);
        return order is null ? Error.NotFound("La cuenta") : order;
    }
}

internal sealed class OpenOrderHandler(
    IAppDbContext db, ICurrentUser me, IRealtimeNotifier notifier, TimeProvider clock) : IRequestHandler<OpenOrder, Guid>
{
    public async Task<Result<Guid>> Handle(OpenOrder request, CancellationToken ct)
    {
        if (!await db.Tables.AnyAsync(t => t.Id == request.TableId && !t.IsArchived, ct))
            return Error.NotFound("La mesa");
        // Un índice único parcial cubre el caso de dos personas abriendo a la vez.
        if (await db.Orders.AnyAsync(o => o.TableId == request.TableId && o.ClosedAt == null, ct))
            return Error.Conflict("mesa_ocupada", "La mesa ya tiene una cuenta abierta.");
        var order = new Order
        {
            TableId = request.TableId, WaiterId = me.Id, Guests = request.Guests, OpenedAt = clock.GetUtcNow()
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return order.Id;
    }
}

internal sealed class AddOrderItemHandler(
    IAppDbContext db, OrderAccess access, IRealtimeNotifier notifier, TimeProvider clock)
    : IRequestHandler<AddOrderItem, Guid>
{
    public async Task<Result<Guid>> Handle(AddOrderItem request, CancellationToken ct)
    {
        var order = await access.LoadAsync(request.OrderId, ct);
        if (!order.IsSuccess) return order.Error!;
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.ProductId, ct);
        if (product is null) return Error.NotFound("El producto");
        var item = order.Value.AddItem(
            product, request.Quantity, request.Notes?.Trim() ?? "", request.Seat, clock.GetUtcNow());
        if (!item.IsSuccess) return item.Error!;
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return item.Value.Id;
    }
}

internal sealed class ChangeOrderItemHandler(IAppDbContext db, OrderAccess access, IRealtimeNotifier notifier)
    : IRequestHandler<ChangeOrderItem, Unit>
{
    public async Task<Result<Unit>> Handle(ChangeOrderItem request, CancellationToken ct)
    {
        var order = await access.LoadAsync(request.OrderId, ct);
        if (!order.IsSuccess) return order.Error!;
        var item = order.Value.ChangeDraft(request.ItemId, request.Quantity, request.Notes?.Trim() ?? "");
        if (!item.IsSuccess) return item.Error!;
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return Unit.Value;
    }
}

internal sealed class RemoveOrderItemHandler(IAppDbContext db, OrderAccess access, IRealtimeNotifier notifier)
    : IRequestHandler<RemoveOrderItem, Unit>
{
    public async Task<Result<Unit>> Handle(RemoveOrderItem request, CancellationToken ct)
    {
        var order = await access.LoadAsync(request.OrderId, ct);
        if (!order.IsSuccess) return order.Error!;
        var item = order.Value.RemoveDraft(request.ItemId);
        if (!item.IsSuccess) return item.Error!;
        db.OrderItems.Remove(item.Value);
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return Unit.Value;
    }
}

internal sealed class SendOrderHandler(
    IAppDbContext db, OrderAccess access, ITicketNumbers numbers, RecipeStock recipes, IRealtimeNotifier notifier,
    TimeProvider clock) : IRequestHandler<SendOrder, List<int>>
{
    public async Task<Result<List<int>>> Handle(SendOrder request, CancellationToken ct)
    {
        var stockChanged = false;
        // Pedido, comandas e inventario se guardan juntos o no se guarda nada.
        var result = await db.InTransactionAsync<List<int>>(async () =>
        {
            var order = await access.LoadAsync(request.OrderId, ct);
            if (!order.IsSuccess) return order.Error!;
            var now = clock.GetUtcNow();
            var stations = order.Value.StationsToSend();
            var first = stations.Count == 0 ? 0 : await numbers.ReserveAsync(stations.Count, ct);
            var sent = order.Value.Items.Where(i => i.Status == ItemStatus.SinEnviar).ToList();
            var tickets = order.Value.Send(
                stations.Select((s, i) => (s, n: first + i)).ToDictionary(x => x.s, x => x.n), now);
            if (!tickets.IsSuccess) return tickets.Error!;
            var consumed = await recipes.ConsumeAsync(sent, now, ct);
            if (!consumed.IsSuccess) return consumed.Error!;
            stockChanged = consumed.Value;
            await db.SaveChangesAsync(ct);
            return tickets.Value.Select(t => t.Number).ToList();
        }, ct);
        if (!result.IsSuccess) return result;
        // Se avisa después de guardar: si el aviso falla, cocina lo recupera al recargar.
        await notifier.OrdersChangedAsync(ct);
        if (stockChanged) await notifier.MenuChangedAsync(ct);
        return result;
    }
}

internal sealed class DeliverOrderItemHandler(IAppDbContext db, OrderAccess access, IRealtimeNotifier notifier)
    : IRequestHandler<DeliverOrderItem, Unit>
{
    public async Task<Result<Unit>> Handle(DeliverOrderItem request, CancellationToken ct)
    {
        var order = await access.LoadAsync(request.OrderId, ct);
        if (!order.IsSuccess) return order.Error!;
        var item = order.Value.Deliver(request.ItemId);
        if (!item.IsSuccess) return item.Error!;
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return Unit.Value;
    }
}

internal sealed class CancelOrderItemHandler(
    IAppDbContext db, OrderAccess access, RecipeStock recipes, IRealtimeNotifier notifier, TimeProvider clock)
    : IRequestHandler<CancelOrderItem, Unit>
{
    public async Task<Result<Unit>> Handle(CancelOrderItem request, CancellationToken ct)
    {
        var stockChanged = false;
        var result = await db.InTransactionAsync<Unit>(async () =>
        {
            var order = await access.LoadAsync(request.OrderId, ct);
            if (!order.IsSuccess) return order.Error!;
            var reason = request.Reason.Trim();
            var item = order.Value.Cancel(request.ItemId, reason);
            if (!item.IsSuccess) return item.Error!;
            var returned = await recipes.CancelAsync(item.Value, request.Restock, reason, clock.GetUtcNow(), ct);
            if (!returned.IsSuccess) return returned.Error!;
            stockChanged = returned.Value;
            await db.SaveChangesAsync(ct);
            return Unit.Value;
        }, ct);
        if (!result.IsSuccess) return result;
        await notifier.OrdersChangedAsync(ct);
        if (stockChanged) await notifier.MenuChangedAsync(ct);
        return result;
    }
}

internal sealed class RequestBillHandler(IAppDbContext db, OrderAccess access, IRealtimeNotifier notifier)
    : IRequestHandler<RequestBill, Unit>
{
    public async Task<Result<Unit>> Handle(RequestBill request, CancellationToken ct)
    {
        var order = await access.LoadAsync(request.OrderId, ct);
        if (!order.IsSuccess) return order.Error!;
        var result = order.Value.RequestBill();
        if (!result.IsSuccess) return result;
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return result;
    }
}

internal sealed class CloseOrderHandler(
    IAppDbContext db, OrderAccess access, ICurrentUser me, ISequences sequences, IRealtimeNotifier notifier,
    TimeProvider clock) : IRequestHandler<CloseOrder, Unit>
{
    public async Task<Result<Unit>> Handle(CloseOrder request, CancellationToken ct)
    {
        var order = await access.LoadAsync(request.OrderId, ct);
        if (!order.IsSuccess) return order.Error!;
        // El mesero solo puede liberar una mesa sin consumo.
        if (me.Role == UserRole.Mesero && order.Value.HasConsumption)
            return Error.Forbidden("Solo caja puede cerrar una cuenta con consumo.");
        int? receipt = order.Value.HasConsumption && order.Value.ClosesWith(0)
            ? await sequences.NextAsync(ISequences.Receipt, ct) : null;
        var result = order.Value.Close(receipt, clock.GetUtcNow());
        if (!result.IsSuccess) return result;
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return result;
    }
}
