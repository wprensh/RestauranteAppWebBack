using FluentValidation;
using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features.Cash;

public sealed record MethodTotal(PaymentMethod Method, decimal Sales, decimal Tips, decimal Refunds);
public sealed record MovementDto(Guid Id, decimal Amount, string Reason, string UserName, DateTimeOffset CreatedAt);
public sealed record ShiftDto(
    Guid Id, int Number, string OpenedBy, DateTimeOffset OpenedAt, string? ClosedBy, DateTimeOffset? ClosedAt,
    decimal OpeningCash, decimal ExpectedCash, decimal? CountedCash, string? DifferenceReason,
    int Receipts, List<MethodTotal> Methods, List<MovementDto> Movements);
public sealed record ShiftListItem(
    Guid Id, int Number, string OpenedBy, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, decimal? Difference);
public sealed record CurrentShift(ShiftDto? Shift, int OpenOrders);
public sealed record SaleDto(
    Guid OrderId, int ReceiptNumber, int TableNumber, string WaiterName, DateTimeOffset ClosedAt,
    decimal Total, decimal Tips, decimal Refunded);
public sealed record CashReport(int Receipts, List<MethodTotal> Methods, List<SaleDto> Sales);

public sealed record GetCurrentShift : IRequest<CurrentShift>;
public sealed record GetShift(Guid Id) : IRequest<ShiftDto>;
public sealed record ListShifts(DateTimeOffset From, DateTimeOffset To) : IRequest<List<ShiftListItem>>;
public sealed record GetCashReport(DateTimeOffset From, DateTimeOffset To) : IRequest<CashReport>;
public sealed record OpenShift(decimal OpeningCash) : IRequest<Guid>;
public sealed record AddCashMovement(Guid Id, bool IsIncome, decimal Amount, string Reason) : IRequest<Unit>;
public sealed record CloseShift(Guid Id, decimal CountedCash, string? Reason) : IRequest<Unit>;

internal sealed class OpenShiftValidator : AbstractValidator<OpenShift>
{
    public OpenShiftValidator() => RuleFor(x => x.OpeningCash).Money(0);
}

internal sealed class AddCashMovementValidator : AbstractValidator<AddCashMovement>
{
    public AddCashMovementValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Amount).Money(0.01m);
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Escribe el motivo.").MaximumLength(200);
    }
}

internal sealed class CloseShiftValidator : AbstractValidator<CloseShift>
{
    public CloseShiftValidator()
    {
        RuleFor(x => x.CountedCash).Money(0);
        RuleFor(x => x.Reason).MaximumLength(200).WithMessage("Usa máximo 200 caracteres.");
    }
}

internal sealed class DateRangeValidator
{
    public static Error? Check(DateTimeOffset from, DateTimeOffset to) => to <= from || to - from > TimeSpan.FromDays(32)
        ? Error.Invalid("rango_invalido", "Elige un rango de hasta 31 días.") : null;
}

/// <summary>Única fuente de los totales: el turno, el cierre y los resúmenes usan las mismas sumas.</summary>
internal sealed class CashTotals(IAppDbContext db)
{
    public async Task<List<MethodTotal>> ByMethodAsync(
        IQueryable<Payment> payments, IQueryable<Refund> refunds, CancellationToken ct)
    {
        var sales = await payments.GroupBy(p => p.Method)
            .Select(g => new { Method = g.Key, Sales = g.Sum(p => p.Amount), Tips = g.Sum(p => p.Tip) }).ToListAsync(ct);
        var returned = await refunds.GroupBy(r => r.Method)
            .Select(g => new { Method = g.Key, Total = g.Sum(r => r.Amount) }).ToListAsync(ct);
        return Enum.GetValues<PaymentMethod>().Select(m => new MethodTotal(m,
            sales.Find(s => s.Method == m)?.Sales ?? 0, sales.Find(s => s.Method == m)?.Tips ?? 0,
            returned.Find(r => r.Method == m)?.Total ?? 0)).ToList();
    }

    public Task<List<MethodTotal>> OfShiftAsync(Guid shiftId, CancellationToken ct) => ByMethodAsync(
        db.Payments.AsNoTracking().Where(p => p.ShiftId == shiftId),
        db.Refunds.AsNoTracking().Where(r => r.ShiftId == shiftId), ct);

    public async Task<decimal> ExpectedCashAsync(CashShift shift, CancellationToken ct)
    {
        var movements = await db.CashMovements.Where(m => m.ShiftId == shift.Id).SumAsync(m => m.Amount, ct);
        return Expected(shift.OpeningCash, movements, await OfShiftAsync(shift.Id, ct));
    }

    /// <summary>La propina en efectivo también está en el cajón, así que cuenta para el arqueo.</summary>
    public static decimal Expected(decimal opening, decimal movements, List<MethodTotal> methods)
    {
        var cash = methods.Single(m => m.Method == PaymentMethod.Efectivo);
        return opening + movements + cash.Sales + cash.Tips - cash.Refunds;
    }

    public async Task<ShiftDto?> DescribeAsync(IQueryable<CashShift> query, CancellationToken ct)
    {
        var s = await query.AsNoTracking().Select(s => new
        {
            s.Id, s.Number, OpenedBy = s.OpenedBy!.Name, s.OpenedAt,
            ClosedBy = s.ClosedBy == null ? null : s.ClosedBy.Name, s.ClosedAt,
            s.OpeningCash, s.ExpectedCash, s.CountedCash, s.DifferenceReason
        }).FirstOrDefaultAsync(ct);
        if (s is null) return null;
        var movements = await db.CashMovements.AsNoTracking().Where(m => m.ShiftId == s.Id).OrderBy(m => m.CreatedAt)
            .Select(m => new MovementDto(m.Id, m.Amount, m.Reason, m.User!.Name, m.CreatedAt)).ToListAsync(ct);
        var methods = await OfShiftAsync(s.Id, ct);
        var receipts = await db.Payments.Where(p => p.ShiftId == s.Id).Select(p => p.OrderId).Distinct().CountAsync(ct);
        return new ShiftDto(s.Id, s.Number, s.OpenedBy, s.OpenedAt, s.ClosedBy, s.ClosedAt, s.OpeningCash,
            s.ExpectedCash ?? Expected(s.OpeningCash, movements.Sum(m => m.Amount), methods),
            s.CountedCash, s.DifferenceReason, receipts, methods, movements);
    }
}

internal sealed class GetCurrentShiftHandler(IAppDbContext db, CashTotals totals)
    : IRequestHandler<GetCurrentShift, CurrentShift>
{
    public async Task<Result<CurrentShift>> Handle(GetCurrentShift request, CancellationToken ct) => new CurrentShift(
        await totals.DescribeAsync(db.CashShifts.Where(s => s.ClosedAt == null), ct),
        await db.Orders.CountAsync(o => o.ClosedAt == null, ct));
}

internal sealed class GetShiftHandler(IAppDbContext db, CashTotals totals) : IRequestHandler<GetShift, ShiftDto>
{
    public async Task<Result<ShiftDto>> Handle(GetShift request, CancellationToken ct)
    {
        var shift = await totals.DescribeAsync(db.CashShifts.Where(s => s.Id == request.Id), ct);
        return shift is null ? Error.NotFound("El turno") : shift;
    }
}

internal sealed class ListShiftsHandler(IAppDbContext db) : IRequestHandler<ListShifts, List<ShiftListItem>>
{
    public async Task<Result<List<ShiftListItem>>> Handle(ListShifts request, CancellationToken ct)
    {
        var (from, to) = (request.From.ToUniversalTime(), request.To.ToUniversalTime());
        if (DateRangeValidator.Check(from, to) is { } error) return error;
        return await db.CashShifts.AsNoTracking().Where(s => s.OpenedAt >= from && s.OpenedAt < to)
            .OrderByDescending(s => s.OpenedAt)
            .Select(s => new ShiftListItem(
                s.Id, s.Number, s.OpenedBy!.Name, s.OpenedAt, s.ClosedAt, s.CountedCash - s.ExpectedCash))
            .ToListAsync(ct);
    }
}

internal sealed class GetCashReportHandler(IAppDbContext db, CashTotals totals) : IRequestHandler<GetCashReport, CashReport>
{
    public async Task<Result<CashReport>> Handle(GetCashReport request, CancellationToken ct)
    {
        var (from, to) = (request.From.ToUniversalTime(), request.To.ToUniversalTime());
        if (DateRangeValidator.Check(from, to) is { } error) return error;
        var methods = await totals.ByMethodAsync(
            db.Payments.AsNoTracking().Where(p => p.CreatedAt >= from && p.CreatedAt < to),
            db.Refunds.AsNoTracking().Where(r => r.CreatedAt >= from && r.CreatedAt < to), ct);
        var closed = db.Orders.AsNoTracking()
            .Where(o => o.ReceiptNumber != null && o.ClosedAt >= from && o.ClosedAt < to);
        var sales = await closed.OrderByDescending(o => o.ClosedAt).Take(200)
            .Select(o => new SaleDto(o.Id, o.ReceiptNumber!.Value, o.Table!.Number, o.Waiter!.Name, o.ClosedAt!.Value,
                o.PaidAmount, o.Payments.Sum(p => p.Tip), o.Payments.Sum(p => p.RefundedAmount)))
            .ToListAsync(ct);
        return new CashReport(await closed.CountAsync(ct), methods, sales);
    }
}

internal sealed class OpenShiftHandler(
    IAppDbContext db, ICurrentUser me, ISequences sequences, IRealtimeNotifier notifier, TimeProvider clock)
    : IRequestHandler<OpenShift, Guid>
{
    public async Task<Result<Guid>> Handle(OpenShift request, CancellationToken ct)
    {
        if (await db.CashShifts.AnyAsync(s => s.ClosedAt == null, ct))
            return Error.Conflict("caja_abierta", "La caja ya tiene un turno abierto.");
        var shift = new CashShift
        {
            Number = await sequences.NextAsync(ISequences.Shift, ct), OpenedById = me.Id,
            OpenedAt = clock.GetUtcNow(), OpeningCash = request.OpeningCash
        };
        db.CashShifts.Add(shift);
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return shift.Id;
    }
}

internal sealed class AddCashMovementHandler(
    IAppDbContext db, CashTotals totals, ICurrentUser me, IRealtimeNotifier notifier, TimeProvider clock)
    : IRequestHandler<AddCashMovement, Unit>
{
    public async Task<Result<Unit>> Handle(AddCashMovement request, CancellationToken ct)
    {
        if (await db.CashMovements.AnyAsync(m => m.Id == request.Id, ct)) return Unit.Value;
        var shift = await db.CashShifts.FirstOrDefaultAsync(s => s.ClosedAt == null, ct);
        if (shift is null) return Error.Conflict("caja_cerrada", "Abre la caja primero.");
        if (!request.IsIncome && request.Amount > await totals.ExpectedCashAsync(shift, ct))
            return Error.Conflict("sin_efectivo", "No hay suficiente efectivo en la caja.");
        db.CashMovements.Add(new CashMovement
        {
            Id = request.Id, ShiftId = shift.Id, Amount = request.IsIncome ? request.Amount : -request.Amount,
            Reason = request.Reason.Trim(), UserId = me.Id, CreatedAt = clock.GetUtcNow()
        });
        shift.Touch();
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return Unit.Value;
    }
}

internal sealed class CloseShiftHandler(
    IAppDbContext db, CashTotals totals, ICurrentUser me, IRealtimeNotifier notifier, TimeProvider clock)
    : IRequestHandler<CloseShift, Unit>
{
    public async Task<Result<Unit>> Handle(CloseShift request, CancellationToken ct)
    {
        var shift = await db.CashShifts.FirstOrDefaultAsync(s => s.Id == request.Id, ct);
        if (shift is null) return Error.NotFound("El turno");
        // Si entra un pago entre esta suma y el guardado, xmin cambia y el cierre responde 409.
        var expected = await totals.ExpectedCashAsync(shift, ct);
        var result = shift.Close(expected, request.CountedCash, request.Reason, me.Id, clock.GetUtcNow());
        if (!result.IsSuccess) return result;
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return result;
    }
}
