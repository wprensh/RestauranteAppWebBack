using RestauranteApp.Domain.Common;

namespace RestauranteApp.Domain.Entities;

public enum StockUnit { Gramo, Mililitro, Unidad }
public enum MovementKind { Inicial, Compra, Consumo, Merma, Conteo, Devolucion }

/// <summary>
/// Ingrediente o producto en existencia. La cantidad solo cambia con un movimiento, y siempre con la fila
/// bloqueada (IInventoryStore), para que dos comandas simultáneas no gasten lo mismo.
/// </summary>
public sealed class InventoryItem : TenantEntity
{
    public required string Name { get; set; }
    public StockUnit Unit { get; init; }
    public decimal MinStock { get; set; }
    public decimal Stock { get; private set; }
    /// <summary>Costo promedio ponderado por gramo, mililitro o unidad.</summary>
    public decimal AverageCost { get; private set; }
    public bool IsArchived { get; set; }
    /// <summary>
    /// Falso mientras nadie ha contado cuánto hay. En ese estado aporta costo a las recetas, pero no limita
    /// pedidos ni se descuenta. El primer conteo, compra o saldo inicial lo activa.
    /// </summary>
    public bool IsTracked { get; private set; }

    /// <summary>Precio de referencia; la primera compra lo reemplaza por el costo real.</summary>
    public Result<Unit> SetReferenceCost(decimal cost)
    {
        if (IsTracked)
            return Error.Conflict("costo_calculado", "El costo ya se calcula con tus compras y no se edita a mano.");
        AverageCost = cost;
        return Common.Unit.Value;
    }

    public Result<StockMovement> Receive(
        MovementKind kind, decimal quantity, decimal totalCost, string reason, Guid userId, DateTimeOffset now,
        Guid? id = null, Guid? purchaseId = null)
    {
        AverageCost = Math.Round((Stock * AverageCost + totalCost) / (Stock + quantity), 4);
        return Move(kind, quantity, reason, userId, now, id, purchaseId: purchaseId, unitCost: totalCost / quantity);
    }

    /// <param name="quantity">Positiva si entra, negativa si sale.</param>
    public Result<StockMovement> Move(
        MovementKind kind, decimal quantity, string reason, Guid userId, DateTimeOffset now,
        Guid? id = null, Guid? orderItemId = null, Guid? purchaseId = null, decimal? unitCost = null)
    {
        if (kind is MovementKind.Inicial or MovementKind.Compra or MovementKind.Conteo) IsTracked = true;
        if (!IsTracked)
            return Error.Conflict("sin_contar", $"Primero cuenta cuánto {Name} hay.");
        if (Stock + quantity < 0)
            return Error.Conflict("sin_existencias", $"No hay suficiente {Name} en el inventario.");
        Stock += quantity;
        return new StockMovement
        {
            Id = id ?? Guid.CreateVersion7(), ItemId = Id, Kind = kind, Quantity = quantity, StockAfter = Stock,
            UnitCost = Math.Round(unitCost ?? AverageCost, 4), Reason = reason, UserId = userId,
            OrderItemId = orderItemId, PurchaseId = purchaseId, CreatedAt = now
        };
    }
}

/// <summary>Historial de existencias (kardex). No se edita ni se borra.</summary>
public sealed class StockMovement : TenantEntity
{
    public Guid ItemId { get; init; }
    public MovementKind Kind { get; init; }
    public decimal Quantity { get; init; }
    public decimal StockAfter { get; init; }
    public decimal UnitCost { get; init; }
    public string Reason { get; init; } = "";
    public Guid UserId { get; init; }
    public User? User { get; init; }
    public Guid? OrderItemId { get; init; }
    public Guid? PurchaseId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class Purchase : TenantEntity
{
    public required string Supplier { get; init; }
    public decimal Total { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Lo que gasta una porción. Un producto que se revende usa una línea de una unidad.</summary>
public sealed class RecipeLine : TenantEntity
{
    public Guid ProductId { get; init; }
    public Product? Product { get; init; }
    public Guid ItemId { get; init; }
    public InventoryItem? Item { get; init; }
    public decimal Quantity { get; init; }
}
