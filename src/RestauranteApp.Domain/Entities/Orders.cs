using RestauranteApp.Domain.Common;

namespace RestauranteApp.Domain.Entities;

public enum OrderStatus { Abierta, CuentaPedida, Cerrada, Liberada }
public enum ItemStatus { SinEnviar, EnCocina, Listo, Entregado, Anulado }

/// <summary>Cuenta de una mesa. Raíz del agregado: los cambios de sus productos pasan por aquí.</summary>
public sealed class Order : TenantEntity
{
    private readonly List<OrderItem> _items = [];
    private readonly List<KitchenTicket> _tickets = [];
    private readonly List<Payment> _payments = [];

    public Guid TableId { get; init; }
    public DiningTable? Table { get; init; }
    public Guid WaiterId { get; init; }
    public User? Waiter { get; init; }
    public int Guests { get; init; }
    public OrderStatus Status { get; private set; } = OrderStatus.Abierta;
    public DateTimeOffset OpenedAt { get; init; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public decimal PaidAmount { get; private set; }
    public int? ReceiptNumber { get; private set; }
    /// <summary>Cambia con cada modificación: impide, por ejemplo, agregar un plato mientras se cobra.</summary>
    public int Revision { get; private set; }
    public IReadOnlyCollection<OrderItem> Items => _items;
    public IReadOnlyCollection<KitchenTicket> Tickets => _tickets;
    public IReadOnlyCollection<Payment> Payments => _payments;

    public bool IsOpen => ClosedAt is null;
    public decimal Total => _items.Where(i => i.Status != ItemStatus.Anulado).Sum(i => i.UnitPrice * i.Quantity);

    public decimal Balance => Total - PaidAmount;

    public Result<OrderItem> AddItem(Product product, int quantity, string notes, int? seat, DateTimeOffset now)
    {
        if (!IsOpen) return Closed();
        if (product.IsArchived || !product.IsAvailable)
            return Error.Conflict("producto_agotado", $"{product.Name} está agotado.");
        if (seat > Guests) return Error.Invalid("persona_invalida", $"La mesa tiene {Guests} personas.");

        // Pedir algo más anula la solicitud de cuenta.
        Status = OrderStatus.Abierta;
        var item = new OrderItem
        {
            OrderId = Id, ProductId = product.Id, ProductName = product.Name, UnitPrice = product.Price,
            Station = product.Station, Quantity = quantity, Notes = notes, Seat = seat, CreatedAt = now
        };
        _items.Add(item);
        Revision++;
        return item;
    }

    public Result<OrderItem> ChangeDraft(Guid itemId, int quantity, string notes)
    {
        if (!IsOpen) return Closed();
        if (Find(itemId) is not { } item) return Error.NotFound("El producto del pedido");
        if (item.Status != ItemStatus.SinEnviar) return AlreadySent();
        item.Quantity = quantity;
        Revision++;
        item.Notes = notes;
        return item;
    }

    public Result<OrderItem> RemoveDraft(Guid itemId)
    {
        if (!IsOpen) return Closed();
        if (Find(itemId) is not { } item) return Error.NotFound("El producto del pedido");
        if (item.Status != ItemStatus.SinEnviar) return AlreadySent();
        _items.Remove(item);
        Revision++;
        return item;
    }

    public IReadOnlyList<Station> StationsToSend() =>
        [.. _items.Where(i => i.Status == ItemStatus.SinEnviar).Select(i => i.Station).Distinct().Order()];

    /// <summary>Envía lo pendiente: una comanda por estación, marcada como adición si ya hubo otra.</summary>
    public Result<List<KitchenTicket>> Send(IReadOnlyDictionary<Station, int> numbers, DateTimeOffset now)
    {
        if (!IsOpen) return Closed();
        var stations = StationsToSend();
        if (stations.Count == 0) return Error.Conflict("nada_por_enviar", "No hay productos por enviar.");

        var created = new List<KitchenTicket>();
        foreach (var station in stations)
        {
            var ticket = new KitchenTicket
            {
                OrderId = Id, Station = station, Number = numbers[station], SentAt = now,
                IsAddition = _tickets.Any(t => t.Station == station)
            };
            foreach (var item in _items.Where(i => i.Status == ItemStatus.SinEnviar && i.Station == station))
            {
                item.TicketId = ticket.Id;
                item.Status = ItemStatus.EnCocina;
            }
            created.Add(ticket);
        }
        _tickets.AddRange(created);
        Revision++;
        return created;
    }

    public Result<OrderItem> Deliver(Guid itemId)
    {
        if (Find(itemId) is not { } item) return Error.NotFound("El producto del pedido");
        if (item.Status != ItemStatus.Listo)
            return Error.Conflict("no_esta_listo", "Solo se entrega lo que cocina marcó como listo.");
        item.Status = ItemStatus.Entregado;
        return item;
    }

    public Result<OrderItem> Cancel(Guid itemId, string reason)
    {
        if (!IsOpen) return Closed();
        if (Find(itemId) is not { } item) return Error.NotFound("El producto del pedido");
        if (item.Status is ItemStatus.SinEnviar or ItemStatus.Anulado)
            return Error.Conflict("no_se_puede_anular", "Solo se anula un producto ya enviado.");
        if (Total - item.UnitPrice * item.Quantity < PaidAmount)
            return Error.Conflict("ya_pagado", "Ese producto ya se pagó. Cierra la cuenta y haz una devolución.");
        item.Status = ItemStatus.Anulado;
        Revision++;
        item.CancelReason = reason;
        return item;
    }

    public Result<Unit> RequestBill()
    {
        if (!IsOpen) return Closed();
        if (_items.All(i => i.Status == ItemStatus.Anulado))
            return Error.Conflict("cuenta_vacia", "La mesa no tiene consumo.");
        if (_items.Any(i => i.Status == ItemStatus.SinEnviar))
            return Error.Conflict("hay_sin_enviar", "Envía o quita los productos pendientes antes de pedir la cuenta.");
        Status = OrderStatus.CuentaPedida;
        return Unit.Value;
    }

    public bool HasConsumption => _items.Any(i => i.Status != ItemStatus.Anulado);

    private bool HasPendingItems => _items.Any(i => i.Status is ItemStatus.SinEnviar or ItemStatus.EnCocina);

    /// <summary>La cuenta se cierra sola al completar el pago, salvo que cocina aún tenga algo.</summary>
    public bool ClosesWith(decimal amount) => amount == Balance && !HasPendingItems;

    /// <param name="receipt">Número de recibo. Solo se usa si este pago cierra la cuenta.</param>
    public Result<Unit> Pay(decimal amount, int? receipt, DateTimeOffset now)
    {
        if (!IsOpen) return Closed();
        if (_items.Any(i => i.Status == ItemStatus.SinEnviar))
            return Error.Conflict("hay_sin_enviar", "Envía o quita los productos pendientes antes de cobrar.");
        if (amount > Balance)
            return Error.Conflict("pago_excesivo", "El pago supera lo que falta por pagar. Actualiza la cuenta.");
        var closes = ClosesWith(amount);
        PaidAmount += amount;
        Revision++;
        return closes ? Close(receipt, now) : Unit.Value;
    }

    public Result<Unit> Close(int? receipt, DateTimeOffset now)
    {
        if (!IsOpen) return Closed();
        if (HasPendingItems)
            return Error.Conflict("hay_pendientes", "Hay productos sin enviar o todavía en cocina.");
        if (Balance > 0) return Error.Conflict("falta_pagar", "La cuenta todavía no está pagada.");
        Status = HasConsumption ? OrderStatus.Cerrada : OrderStatus.Liberada;
        ReceiptNumber = HasConsumption ? receipt : null;
        Revision++;
        ClosedAt = now;
        return Unit.Value;
    }

    private OrderItem? Find(Guid id) => _items.Find(i => i.Id == id);
    private static Error Closed() => Error.Conflict("cuenta_cerrada", "La cuenta ya está cerrada.");
    private static Error AlreadySent() => Error.Conflict("ya_enviado", "El producto ya se envió a cocina.");
}

public sealed class OrderItem : TenantEntity
{
    public Guid OrderId { get; init; }
    public Guid ProductId { get; init; }
    /// <summary>Nombre y precio se copian: cambiar el menú no altera cuentas abiertas.</summary>
    public required string ProductName { get; init; }
    public decimal UnitPrice { get; init; }
    /// <summary>Costo de los ingredientes al enviarse. Nulo si el plato no tenía receta.</summary>
    public decimal? UnitCost { get; private set; }
    public Station Station { get; init; }
    public int Quantity { get; internal set; }
    public string Notes { get; internal set; } = "";
    public int? Seat { get; init; }
    public ItemStatus Status { get; internal set; } = ItemStatus.SinEnviar;
    public Guid? TicketId { get; internal set; }
    public string? CancelReason { get; internal set; }
    public DateTimeOffset CreatedAt { get; init; }

    public void SetCost(decimal cost) => UnitCost = cost;

    public Result<Unit> SetReady(bool ready)
    {
        if (Status == (ready ? ItemStatus.EnCocina : ItemStatus.Listo))
        {
            Status = ready ? ItemStatus.Listo : ItemStatus.EnCocina;
            return Unit.Value;
        }
        return Error.Conflict("estado_cambiado", "El producto cambió de estado. Actualiza la pantalla.");
    }
}

public sealed class KitchenTicket : TenantEntity
{
    public Guid OrderId { get; init; }
    public Order? Order { get; init; }
    public int Number { get; init; }
    public Station Station { get; init; }
    public bool IsAddition { get; init; }
    public DateTimeOffset SentAt { get; init; }
    public List<OrderItem> Items { get; } = [];
}

/// <summary>Consecutivo de comandas por restaurante.</summary>
public sealed class TicketCounter : IMustHaveTenant
{
    public Guid TenantId { get; set; }
    public int Value { get; set; }
}
