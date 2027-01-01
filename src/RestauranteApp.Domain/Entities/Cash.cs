using RestauranteApp.Domain.Common;

namespace RestauranteApp.Domain.Entities;

public enum PaymentMethod { Efectivo, Tarjeta, Transferencia }

/// <summary>Turno de caja. Solo hay uno abierto por restaurante; una vez cerrado no se edita.</summary>
public sealed class CashShift : TenantEntity
{
    public int Number { get; init; }
    public Guid OpenedById { get; init; }
    public User? OpenedBy { get; init; }
    public DateTimeOffset OpenedAt { get; init; }
    public decimal OpeningCash { get; init; }
    public Guid? ClosedById { get; private set; }
    public User? ClosedBy { get; init; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public decimal? ExpectedCash { get; private set; }
    public decimal? CountedCash { get; private set; }
    public string? DifferenceReason { get; private set; }
    /// <summary>Cambia con cada operación: impide cerrar el turno mientras entra un pago.</summary>
    public int Revision { get; private set; }

    public void Touch() => Revision++;

    public Result<Unit> Close(decimal expected, decimal counted, string? reason, Guid userId, DateTimeOffset now)
    {
        if (ClosedAt is not null) return Error.Conflict("turno_cerrado", "El turno ya está cerrado.");
        if (counted != expected && string.IsNullOrWhiteSpace(reason))
            return Error.Invalid("falta_motivo", "El conteo no coincide con lo esperado. Escribe el motivo.");
        ExpectedCash = expected;
        CountedCash = counted;
        DifferenceReason = counted == expected ? null : reason!.Trim();
        ClosedById = userId;
        ClosedAt = now;
        Touch();
        return Unit.Value;
    }
}

/// <summary>Dinero que entra o sale de la caja sin ser una venta. Las salidas son negativas.</summary>
public sealed class CashMovement : TenantEntity
{
    public Guid ShiftId { get; init; }
    public decimal Amount { get; init; }
    public required string Reason { get; init; }
    public Guid UserId { get; init; }
    public User? User { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class Payment : TenantEntity
{
    private readonly List<Refund> _refunds = [];

    public Guid OrderId { get; init; }
    public Order? Order { get; init; }
    public Guid ShiftId { get; init; }
    public PaymentMethod Method { get; init; }
    public decimal Amount { get; init; }
    /// <summary>Voluntaria. Se guarda aparte porque no es una venta.</summary>
    public decimal Tip { get; init; }
    public decimal? Received { get; init; }
    public string Reference { get; init; } = "";
    public Guid UserId { get; init; }
    public User? User { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public decimal RefundedAmount { get; private set; }
    public IReadOnlyCollection<Refund> Refunds => _refunds;

    public Result<Refund> Refund(Guid id, Guid shiftId, decimal amount, string reason, Guid userId, DateTimeOffset now)
    {
        if (amount > Amount - RefundedAmount)
            return Error.Conflict("devolucion_excesiva", "La devolución supera lo que queda de este pago.");
        RefundedAmount += amount;
        var refund = new Refund
        {
            Id = id, PaymentId = Id, ShiftId = shiftId, Method = Method, Amount = amount, Reason = reason,
            UserId = userId, CreatedAt = now
        };
        _refunds.Add(refund);
        return refund;
    }
}

/// <summary>Devolución. Cuenta en el turno en que se entrega el dinero, no en el de la venta.</summary>
public sealed class Refund : TenantEntity
{
    public Guid PaymentId { get; init; }
    public Guid ShiftId { get; init; }
    public PaymentMethod Method { get; init; }
    public decimal Amount { get; init; }
    public required string Reason { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Consecutivos por restaurante: recibos y turnos.</summary>
public sealed class Sequence : IMustHaveTenant
{
    public Guid TenantId { get; set; }
    public required string Name { get; init; }
    public int Value { get; set; }
}
