using FluentValidation;
using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Application.Features.Orders;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features.Cash;

/// <summary>El cliente genera el Id: repetir la petición por una falla de red no cobra dos veces.</summary>
public sealed record PayOrder(
    Guid OrderId, Guid Id, PaymentMethod Method, decimal Amount, decimal Tip, decimal? Received, string? Reference)
    : IRequest<PaymentResult>;
public sealed record PaymentResult(Guid Id, bool OrderClosed, int? ReceiptNumber, decimal Balance, decimal Change);
public sealed record RefundPayment(Guid Id, Guid PaymentId, decimal Amount, string Reason) : IRequest<Unit>;

internal static class MoneyRules
{
    public const decimal Max = 99_999_999;

    public static IRuleBuilderOptions<T, decimal> Money<T>(this IRuleBuilder<T, decimal> rule, decimal min) => rule
        .InclusiveBetween(min, Max).WithMessage("Escribe un valor válido.")
        .PrecisionScale(12, 2, true).WithMessage("Usa máximo dos decimales.");
}

internal sealed class PayOrderValidator : AbstractValidator<PayOrder>
{
    public PayOrderValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Method).IsInEnum();
        RuleFor(x => x.Amount).Money(0.01m);
        RuleFor(x => x.Tip).Money(0);
        RuleFor(x => x.Reference).MaximumLength(60).WithMessage("Usa máximo 60 caracteres.");
        When(x => x.Method == PaymentMethod.Efectivo && x.Received is not null, () =>
            RuleFor(x => x.Received!.Value).Money(0).Must((x, received) => received >= x.Amount + x.Tip)
                .WithMessage("Lo recibido no alcanza para el pago.").OverridePropertyName("received"));
    }
}

internal sealed class RefundPaymentValidator : AbstractValidator<RefundPayment>
{
    public RefundPaymentValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Amount).Money(0.01m);
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Escribe el motivo.").MaximumLength(200);
    }
}

internal sealed class PayOrderHandler(
    IAppDbContext db, OrderAccess access, ICurrentUser me, ISequences sequences, IRealtimeNotifier notifier,
    TimeProvider clock) : IRequestHandler<PayOrder, PaymentResult>
{
    public async Task<Result<PaymentResult>> Handle(PayOrder request, CancellationToken ct)
    {
        var loaded = await access.LoadAsync(request.OrderId, ct);
        if (!loaded.IsSuccess) return loaded.Error!;
        var order = loaded.Value;

        var previous = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.Id, ct);
        if (previous is not null)
            return previous.OrderId == order.Id
                ? Describe(previous, order)
                : Error.Conflict("pago_repetido", "Ese pago pertenece a otra cuenta.");

        var shift = await db.CashShifts.FirstOrDefaultAsync(s => s.ClosedAt == null, ct);
        if (shift is null) return Error.Conflict("caja_cerrada", "Abre la caja antes de cobrar.");

        var now = clock.GetUtcNow();
        int? receipt = order.IsOpen && order.ClosesWith(request.Amount)
            ? await sequences.NextAsync(ISequences.Receipt, ct) : null;
        var paid = order.Pay(request.Amount, receipt, now);
        if (!paid.IsSuccess) return paid.Error!;

        var payment = new Payment
        {
            Id = request.Id, OrderId = order.Id, ShiftId = shift.Id, Method = request.Method, Amount = request.Amount,
            Tip = request.Tip, Received = request.Method == PaymentMethod.Efectivo ? request.Received : null,
            Reference = request.Reference?.Trim() ?? "", UserId = me.Id, CreatedAt = now
        };
        db.Payments.Add(payment);
        shift.Touch();
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return Describe(payment, order);
    }

    private static PaymentResult Describe(Payment payment, Order order) => new(
        payment.Id, !order.IsOpen, order.ReceiptNumber, order.Balance,
        payment.Received is { } received ? received - payment.Amount - payment.Tip : 0);
}

internal sealed class RefundPaymentHandler(
    IAppDbContext db, CashTotals totals, ICurrentUser me, IRealtimeNotifier notifier, TimeProvider clock)
    : IRequestHandler<RefundPayment, Unit>
{
    public async Task<Result<Unit>> Handle(RefundPayment request, CancellationToken ct)
    {
        if (await db.Refunds.AnyAsync(r => r.Id == request.Id, ct)) return Unit.Value;
        var payment = await db.Payments.Include(p => p.Order).FirstOrDefaultAsync(p => p.Id == request.PaymentId, ct);
        if (payment is null) return Error.NotFound("El pago");
        if (payment.Order!.IsOpen)
            return Error.Conflict("cuenta_abierta", "La devolución se hace cuando la cuenta ya está cerrada.");
        var shift = await db.CashShifts.FirstOrDefaultAsync(s => s.ClosedAt == null, ct);
        if (shift is null) return Error.Conflict("caja_cerrada", "Abre la caja antes de devolver dinero.");
        if (payment.Method == PaymentMethod.Efectivo && request.Amount > await totals.ExpectedCashAsync(shift, ct))
            return Error.Conflict("sin_efectivo", "No hay suficiente efectivo en la caja.");

        var refund = payment.Refund(
            request.Id, shift.Id, request.Amount, request.Reason.Trim(), me.Id, clock.GetUtcNow());
        if (!refund.IsSuccess) return refund.Error!;
        shift.Touch();
        await db.SaveChangesAsync(ct);
        await notifier.OrdersChangedAsync(ct);
        return Unit.Value;
    }
}
