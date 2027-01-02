using FluentValidation;
using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features.Inventory;

/// <param name="AverageCost">Nulo si quien consulta no administra: los costos no se exponen a todo el equipo.</param>
public sealed record InventoryItemDto(
    Guid Id, string Name, StockUnit Unit, decimal Stock, decimal MinStock, decimal? AverageCost, bool IsTracked);
public sealed record StockMovementDto(
    Guid Id, MovementKind Kind, decimal Quantity, decimal StockAfter, string Reason, string UserName, DateTimeOffset CreatedAt);
public sealed record RecipeLineDto(
    Guid ItemId, string Name, StockUnit Unit, decimal Quantity, decimal Stock, decimal AverageCost, bool IsTracked);
public sealed record RecipeDto(Guid ProductId, string ProductName, decimal Price, List<RecipeLineDto> Lines);

public sealed record ListInventory : IRequest<List<InventoryItemDto>>;
public sealed record ListStockMovements(Guid ItemId) : IRequest<List<StockMovementDto>>;
public sealed record CreateInventoryItem(
    string Name, StockUnit Unit, decimal MinStock, decimal? OpeningStock, decimal OpeningValue) : IRequest<Guid>;
public sealed record UpdateInventoryItem(Guid Id, string Name, decimal MinStock, decimal? ReferenceCost) : IRequest<Unit>;
public sealed record ArchiveInventoryItem(Guid Id) : IRequest<Unit>;
public sealed record PurchaseLine(Guid ItemId, decimal Quantity, decimal TotalCost);
public sealed record RegisterPurchase(Guid Id, string Supplier, List<PurchaseLine> Lines) : IRequest<Unit>;
public sealed record RegisterWaste(Guid Id, Guid ItemId, decimal Quantity, string Reason) : IRequest<Unit>;
public sealed record RegisterCount(Guid Id, Guid ItemId, decimal Counted, string? Reason) : IRequest<Unit>;
public sealed record GetRecipe(Guid ProductId) : IRequest<RecipeDto>;
public sealed record RecipeInput(Guid ItemId, decimal Quantity);
public sealed record SaveRecipe(Guid ProductId, List<RecipeInput> Lines) : IRequest<Unit>;

internal static class QuantityRules
{
    public static IRuleBuilderOptions<T, decimal> Quantity<T>(this IRuleBuilder<T, decimal> rule, decimal min) => rule
        .InclusiveBetween(min, 99_999_999).WithMessage("Escribe una cantidad válida.")
        .PrecisionScale(11, 3, true).WithMessage("Usa máximo tres decimales.");

    public static IRuleBuilderOptions<T, decimal> Cost<T>(this IRuleBuilder<T, decimal> rule) => rule
        .InclusiveBetween(0, 999_999_999).WithMessage("Escribe un costo válido.")
        .PrecisionScale(12, 2, true).WithMessage("Usa máximo dos decimales.");
}

internal sealed class CreateInventoryItemValidator : AbstractValidator<CreateInventoryItem>
{
    public CreateInventoryItemValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Escribe el nombre.").MaximumLength(120);
        RuleFor(x => x.Unit).IsInEnum();
        RuleFor(x => x.MinStock).Quantity(0);
        RuleFor(x => x.OpeningStock!.Value).Quantity(0).When(x => x.OpeningStock is not null)
            .OverridePropertyName("openingStock");
        RuleFor(x => x.OpeningValue).Cost();
        RuleFor(x => x.OpeningValue).Equal(0).When(x => x.OpeningStock is null or 0)
            .WithMessage("Escribe también la cantidad que tienes.");
    }
}

internal sealed class UpdateInventoryItemValidator : AbstractValidator<UpdateInventoryItem>
{
    public UpdateInventoryItemValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Escribe el nombre.").MaximumLength(120);
        RuleFor(x => x.MinStock).Quantity(0);
        RuleFor(x => x.ReferenceCost!.Value).InclusiveBetween(0, 99_999_999).WithMessage("Escribe un costo válido.")
            .When(x => x.ReferenceCost is not null).OverridePropertyName("referenceCost");
    }
}

internal sealed class RegisterPurchaseValidator : AbstractValidator<RegisterPurchase>
{
    public RegisterPurchaseValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Supplier).NotEmpty().WithMessage("Escribe el proveedor.").MaximumLength(120);
        RuleFor(x => x.Lines).NotEmpty().WithMessage("Agrega al menos un producto.")
            .Must(l => l is null || l.Count <= 100).WithMessage("Usa máximo 100 productos por compra.")
            .Must(l => l is null || l.Select(x => x.ItemId).Distinct().Count() == l.Count)
            .WithMessage("Hay un producto repetido.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.Quantity).Quantity(0.001m);
            line.RuleFor(l => l.TotalCost).Cost();
        });
    }
}

internal sealed class RegisterWasteValidator : AbstractValidator<RegisterWaste>
{
    public RegisterWasteValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Quantity).Quantity(0.001m);
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Escribe el motivo.").MaximumLength(200);
    }
}

internal sealed class RegisterCountValidator : AbstractValidator<RegisterCount>
{
    public RegisterCountValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Counted).Quantity(0);
        RuleFor(x => x.Reason).MaximumLength(200).WithMessage("Usa máximo 200 caracteres.");
    }
}

internal sealed class SaveRecipeValidator : AbstractValidator<SaveRecipe>
{
    public SaveRecipeValidator()
    {
        RuleFor(x => x.Lines).NotNull()
            .Must(l => l is null || l.Count <= 60).WithMessage("Usa máximo 60 ingredientes.")
            .Must(l => l is null || l.Select(x => x.ItemId).Distinct().Count() == l.Count)
            .WithMessage("Hay un ingrediente repetido.");
        RuleForEach(x => x.Lines).ChildRules(line => line.RuleFor(l => l.Quantity).Quantity(0.001m));
    }
}

/// <summary>Une los pedidos con el inventario. Se usa dentro de la transacción que guarda el pedido.</summary>
internal sealed class RecipeStock(IAppDbContext db, IInventoryStore store, ICurrentUser me)
{
    /// <summary>Descuenta los ingredientes de lo que se envía. Devuelve si cambió alguna existencia.</summary>
    public async Task<Result<bool>> ConsumeAsync(IReadOnlyList<OrderItem> sent, DateTimeOffset now, CancellationToken ct)
    {
        var productIds = sent.Select(i => i.ProductId).Distinct().ToList();
        var recipes = (await db.RecipeLines.AsNoTracking().Where(l => productIds.Contains(l.ProductId)).ToListAsync(ct))
            .ToLookup(l => l.ProductId);
        if (recipes.Count == 0) return false;

        var stock = (await store.LockAsync(recipes.SelectMany(l => l.Select(x => x.ItemId)).Distinct().ToList(), ct))
            .ToDictionary(i => i.Id);
        foreach (var need in sent.SelectMany(i => recipes[i.ProductId].Select(l => (Line: l, Item: i)))
                     .GroupBy(x => x.Line.ItemId))
        {
            if (!stock[need.Key].IsTracked) continue;
            if (need.Sum(x => x.Line.Quantity * x.Item.Quantity) <= stock[need.Key].Stock) continue;
            var dishes = string.Join(", ", need.Select(x => x.Item.ProductName).Distinct());
            return Error.Conflict("sin_existencias",
                $"No alcanza {stock[need.Key].Name} para este pedido. Reduce o cambia: {dishes}.");
        }

        foreach (var item in sent)
        {
            // Lo que nadie ha contado aporta su costo, pero no se descuenta.
            decimal cost = 0;
            foreach (var line in recipes[item.ProductId])
            {
                var ingredient = stock[line.ItemId];
                cost += line.Quantity * ingredient.AverageCost;
                if (!ingredient.IsTracked) continue;
                var movement = ingredient.Move(MovementKind.Consumo, -line.Quantity * item.Quantity,
                    $"{item.Quantity} × {item.ProductName}", me.Id, now, orderItemId: item.Id);
                if (!movement.IsSuccess) return movement.Error!;
                db.StockMovements.Add(movement.Value);
            }
            if (recipes.Contains(item.ProductId)) item.SetCost(Math.Round(cost, 2));
        }
        return true;
    }

    /// <summary>
    /// Anulación de algo ya enviado. Si no se alcanzó a preparar, los ingredientes vuelven; si no, quedan como merma.
    /// </summary>
    public async Task<Result<bool>> CancelAsync(
        OrderItem item, bool restock, string reason, DateTimeOffset now, CancellationToken ct)
    {
        var consumed = await db.StockMovements.AsNoTracking()
            .Where(m => m.OrderItemId == item.Id && m.Kind == MovementKind.Consumo).ToListAsync(ct);
        if (consumed.Count == 0) return false;
        var stock = (await store.LockAsync(consumed.Select(m => m.ItemId).Distinct().ToList(), ct)).ToDictionary(i => i.Id);
        var label = $"Anulado: {item.ProductName}. {reason}";
        if (label.Length > 200) label = label[..200];
        foreach (var movement in consumed)
        {
            var back = stock[movement.ItemId].Move(
                MovementKind.Devolucion, -movement.Quantity, label, me.Id, now, orderItemId: item.Id);
            db.StockMovements.Add(back.Value);
            if (restock) continue;
            var waste = stock[movement.ItemId].Move(
                MovementKind.Merma, movement.Quantity, label, me.Id, now, orderItemId: item.Id);
            db.StockMovements.Add(waste.Value);
        }
        return restock;
    }
}

internal sealed class ListInventoryHandler(IAppDbContext db, ICurrentUser me)
    : IRequestHandler<ListInventory, List<InventoryItemDto>>
{
    public async Task<Result<List<InventoryItemDto>>> Handle(ListInventory request, CancellationToken ct)
    {
        var showCost = me.Role == UserRole.Admin;
        return await db.InventoryItems.AsNoTracking().Where(i => !i.IsArchived).OrderBy(i => i.Name)
            .Select(i => new InventoryItemDto(
                i.Id, i.Name, i.Unit, i.Stock, i.MinStock, showCost ? i.AverageCost : null, i.IsTracked)).ToListAsync(ct);
    }
}

internal sealed class ListStockMovementsHandler(IAppDbContext db)
    : IRequestHandler<ListStockMovements, List<StockMovementDto>>
{
    public async Task<Result<List<StockMovementDto>>> Handle(ListStockMovements request, CancellationToken ct)
    {
        if (!await db.InventoryItems.AnyAsync(i => i.Id == request.ItemId, ct)) return Error.NotFound("El producto");
        return await db.StockMovements.AsNoTracking().Where(m => m.ItemId == request.ItemId)
            .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Take(200)
            .Select(m => new StockMovementDto(
                m.Id, m.Kind, m.Quantity, m.StockAfter, m.Reason, m.User!.Name, m.CreatedAt)).ToListAsync(ct);
    }
}

internal sealed class CreateInventoryItemHandler(IAppDbContext db, ICurrentUser me, TimeProvider clock)
    : IRequestHandler<CreateInventoryItem, Guid>
{
    public async Task<Result<Guid>> Handle(CreateInventoryItem request, CancellationToken ct)
    {
        var name = request.Name.Trim();
        if (await db.InventoryItems.AnyAsync(i => !i.IsArchived && i.Name == name, ct))
            return Error.Conflict("nombre_repetido", $"{name} ya está en el inventario.");
        var item = new InventoryItem { Name = name, Unit = request.Unit, MinStock = request.MinStock };
        db.InventoryItems.Add(item);
        if (request.OpeningStock is { } opening)
        {
            var now = clock.GetUtcNow();
            db.StockMovements.Add(opening > 0
                ? item.Receive(MovementKind.Inicial, opening, request.OpeningValue, "Saldo inicial", me.Id, now).Value
                : item.Move(MovementKind.Inicial, 0, "Saldo inicial", me.Id, now).Value);
        }
        await db.SaveChangesAsync(ct);
        return item.Id;
    }
}

internal sealed class UpdateInventoryItemHandler(IAppDbContext db) : IRequestHandler<UpdateInventoryItem, Unit>
{
    public async Task<Result<Unit>> Handle(UpdateInventoryItem request, CancellationToken ct)
    {
        var name = request.Name.Trim();
        var item = await db.InventoryItems.FirstOrDefaultAsync(i => i.Id == request.Id && !i.IsArchived, ct);
        if (item is null) return Error.NotFound("El producto");
        if (await db.InventoryItems.AnyAsync(i => !i.IsArchived && i.Name == name && i.Id != item.Id, ct))
            return Error.Conflict("nombre_repetido", $"{name} ya está en el inventario.");
        item.Name = name;
        item.MinStock = request.MinStock;
        if (request.ReferenceCost is { } cost && !item.IsTracked) item.SetReferenceCost(Math.Round(cost, 4));
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

internal sealed class ArchiveInventoryItemHandler(IAppDbContext db) : IRequestHandler<ArchiveInventoryItem, Unit>
{
    public async Task<Result<Unit>> Handle(ArchiveInventoryItem request, CancellationToken ct)
    {
        var item = await db.InventoryItems.FirstOrDefaultAsync(i => i.Id == request.Id && !i.IsArchived, ct);
        if (item is null) return Error.NotFound("El producto");
        var dish = await db.RecipeLines.Where(l => l.ItemId == item.Id && !l.Product!.IsArchived)
            .Select(l => l.Product!.Name).FirstOrDefaultAsync(ct);
        if (dish is not null)
            return Error.Conflict("en_uso", $"{item.Name} está en la receta de {dish}. Quítalo de la receta primero.");
        item.IsArchived = true;
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

internal sealed class RegisterPurchaseHandler(
    IAppDbContext db, IInventoryStore store, ICurrentUser me, IRealtimeNotifier notifier, TimeProvider clock)
    : IRequestHandler<RegisterPurchase, Unit>
{
    public async Task<Result<Unit>> Handle(RegisterPurchase request, CancellationToken ct)
    {
        if (await db.Purchases.AnyAsync(p => p.Id == request.Id, ct)) return Unit.Value;
        var result = await db.InTransactionAsync<Unit>(async () =>
        {
            var now = clock.GetUtcNow();
            var stock = (await store.LockAsync(request.Lines.Select(l => l.ItemId).ToList(), ct))
                .Where(i => !i.IsArchived).ToDictionary(i => i.Id);
            if (stock.Count != request.Lines.Count) return Error.NotFound("Uno de los productos");
            var supplier = request.Supplier.Trim();
            db.Purchases.Add(new Purchase
            {
                Id = request.Id, Supplier = supplier, Total = request.Lines.Sum(l => l.TotalCost), UserId = me.Id, CreatedAt = now
            });
            foreach (var line in request.Lines)
                db.StockMovements.Add(stock[line.ItemId].Receive(MovementKind.Compra, line.Quantity, line.TotalCost,
                    supplier, me.Id, now, purchaseId: request.Id).Value);
            await db.SaveChangesAsync(ct);
            return Unit.Value;
        }, ct);
        if (result.IsSuccess) await notifier.MenuChangedAsync(ct);
        return result;
    }
}

internal sealed class RegisterWasteHandler(
    IAppDbContext db, IInventoryStore store, ICurrentUser me, IRealtimeNotifier notifier, TimeProvider clock)
    : IRequestHandler<RegisterWaste, Unit>
{
    public async Task<Result<Unit>> Handle(RegisterWaste request, CancellationToken ct)
    {
        if (await db.StockMovements.AnyAsync(m => m.Id == request.Id, ct)) return Unit.Value;
        var result = await db.InTransactionAsync<Unit>(async () =>
        {
            var item = (await store.LockAsync([request.ItemId], ct)).SingleOrDefault(i => !i.IsArchived);
            if (item is null) return Error.NotFound("El producto");
            var movement = item.Move(
                MovementKind.Merma, -request.Quantity, request.Reason.Trim(), me.Id, clock.GetUtcNow(), request.Id);
            if (!movement.IsSuccess) return movement.Error!;
            db.StockMovements.Add(movement.Value);
            await db.SaveChangesAsync(ct);
            return Unit.Value;
        }, ct);
        if (result.IsSuccess) await notifier.MenuChangedAsync(ct);
        return result;
    }
}

internal sealed class RegisterCountHandler(
    IAppDbContext db, IInventoryStore store, ICurrentUser me, IRealtimeNotifier notifier, TimeProvider clock)
    : IRequestHandler<RegisterCount, Unit>
{
    public async Task<Result<Unit>> Handle(RegisterCount request, CancellationToken ct)
    {
        if (await db.StockMovements.AnyAsync(m => m.Id == request.Id, ct)) return Unit.Value;
        var result = await db.InTransactionAsync<Unit>(async () =>
        {
            var item = (await store.LockAsync([request.ItemId], ct)).SingleOrDefault(i => !i.IsArchived);
            if (item is null) return Error.NotFound("El producto");
            var reason = string.IsNullOrWhiteSpace(request.Reason) ? "Conteo físico" : request.Reason.Trim();
            db.StockMovements.Add(item.Move(
                MovementKind.Conteo, request.Counted - item.Stock, reason, me.Id, clock.GetUtcNow(), request.Id).Value);
            await db.SaveChangesAsync(ct);
            return Unit.Value;
        }, ct);
        if (result.IsSuccess) await notifier.MenuChangedAsync(ct);
        return result;
    }
}

internal sealed class GetRecipeHandler(IAppDbContext db) : IRequestHandler<GetRecipe, RecipeDto>
{
    public async Task<Result<RecipeDto>> Handle(GetRecipe request, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.ProductId && !p.IsArchived, ct);
        if (product is null) return Error.NotFound("El plato");
        var lines = await db.RecipeLines.AsNoTracking().Where(l => l.ProductId == product.Id).OrderBy(l => l.Item!.Name)
            .Select(l => new RecipeLineDto(
                l.ItemId, l.Item!.Name, l.Item.Unit, l.Quantity, l.Item.Stock, l.Item.AverageCost, l.Item.IsTracked)).ToListAsync(ct);
        return new RecipeDto(product.Id, product.Name, product.Price, lines);
    }
}

internal sealed class SaveRecipeHandler(IAppDbContext db, IRealtimeNotifier notifier) : IRequestHandler<SaveRecipe, Unit>
{
    public async Task<Result<Unit>> Handle(SaveRecipe request, CancellationToken ct)
    {
        if (!await db.Products.AnyAsync(p => p.Id == request.ProductId && !p.IsArchived, ct)) return Error.NotFound("El plato");
        var ids = request.Lines.Select(l => l.ItemId).ToList();
        if (await db.InventoryItems.CountAsync(i => ids.Contains(i.Id) && !i.IsArchived, ct) != ids.Count)
            return Error.NotFound("Uno de los ingredientes");
        db.RecipeLines.RemoveRange(await db.RecipeLines.Where(l => l.ProductId == request.ProductId).ToListAsync(ct));
        db.RecipeLines.AddRange(request.Lines.Select(l =>
            new RecipeLine { ProductId = request.ProductId, ItemId = l.ItemId, Quantity = l.Quantity }));
        await db.SaveChangesAsync(ct);
        await notifier.MenuChangedAsync(ct);
        return Unit.Value;
    }
}
