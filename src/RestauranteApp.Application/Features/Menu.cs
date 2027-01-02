using FluentValidation;
using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features.Menu;

public sealed record ProductDto(
    Guid Id, Guid CategoryId, string Name, string Description, decimal Price, Station Station, bool IsAvailable,
    int? Portions, bool HasRecipe);
public sealed record CategoryDto(Guid Id, string Name, int SortOrder, List<ProductDto> Products);

public sealed record GetMenu : IRequest<List<CategoryDto>>;
public sealed record SaveCategory(Guid? Id, string Name, int SortOrder) : IRequest<Guid>;
public sealed record SaveProduct(
    Guid? Id, Guid CategoryId, string Name, string Description, decimal Price, Station Station) : IRequest<Guid>;
public sealed record SetProductAvailability(Guid Id, bool IsAvailable) : IRequest<Unit>;
public sealed record ArchiveProduct(Guid Id) : IRequest<Unit>;

internal sealed class SaveCategoryValidator : AbstractValidator<SaveCategory>
{
    public SaveCategoryValidator() =>
        RuleFor(x => x.Name).NotEmpty().WithMessage("Escribe el nombre.").MaximumLength(80);
}

internal sealed class SaveProductValidator : AbstractValidator<SaveProduct>
{
    public SaveProductValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Escribe el nombre.").MaximumLength(120);
        RuleFor(x => x.Description).NotNull().MaximumLength(300).WithMessage("Usa máximo 300 caracteres.");
        RuleFor(x => x.Price).InclusiveBetween(0, 99_999_999).WithMessage("Escribe un precio válido.");
        RuleFor(x => x.Station).IsInEnum();
    }
}

internal sealed class GetMenuHandler(IAppDbContext db) : IRequestHandler<GetMenu, List<CategoryDto>>
{
    public async Task<Result<List<CategoryDto>>> Handle(GetMenu request, CancellationToken ct)
    {
        var menu = await db.Categories.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.Name, c.SortOrder,
                c.Products.Where(p => !p.IsArchived).OrderBy(p => p.Name)
                    .Select(p => new ProductDto(
                        p.Id, p.CategoryId, p.Name, p.Description, p.Price, p.Station, p.IsAvailable, null, false))
                    .ToList()))
            .ToListAsync(ct);
        // Porciones que alcanzan según el ingrediente más escaso. Lo que nadie ha contado no limita.
        var portions = (await db.RecipeLines.AsNoTracking().Where(l => !l.Product!.IsArchived)
                .Select(l => new { l.ProductId, l.Quantity, l.Item!.Stock, l.Item.IsTracked }).ToListAsync(ct))
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => g.Any(l => l.IsTracked)
                ? (int?)Math.Min(99_999, g.Where(l => l.IsTracked).Min(l => Math.Floor(l.Stock / l.Quantity)))
                : null);
        return menu.Select(c => c with
        {
            Products = c.Products
                .Select(p => p with { Portions = portions.GetValueOrDefault(p.Id), HasRecipe = portions.ContainsKey(p.Id) }).ToList()
        }).ToList();
    }
}

internal sealed class SaveCategoryHandler(IAppDbContext db, IRealtimeNotifier notifier)
    : IRequestHandler<SaveCategory, Guid>
{
    public async Task<Result<Guid>> Handle(SaveCategory request, CancellationToken ct)
    {
        var category = request.Id is null
            ? new Category { Name = "" }
            : await db.Categories.FirstOrDefaultAsync(c => c.Id == request.Id, ct);
        if (category is null) return Error.NotFound("La categoría");
        category.Name = request.Name.Trim();
        category.SortOrder = request.SortOrder;
        if (request.Id is null) db.Categories.Add(category);
        await db.SaveChangesAsync(ct);
        await notifier.MenuChangedAsync(ct);
        return category.Id;
    }
}

internal sealed class SaveProductHandler(IAppDbContext db, IRealtimeNotifier notifier)
    : IRequestHandler<SaveProduct, Guid>
{
    public async Task<Result<Guid>> Handle(SaveProduct request, CancellationToken ct)
    {
        if (!await db.Categories.AnyAsync(c => c.Id == request.CategoryId, ct)) return Error.NotFound("La categoría");
        var product = request.Id is null
            ? new Product { Name = "" }
            : await db.Products.FirstOrDefaultAsync(p => p.Id == request.Id && !p.IsArchived, ct);
        if (product is null) return Error.NotFound("El producto");
        product.CategoryId = request.CategoryId;
        product.Name = request.Name.Trim();
        product.Description = request.Description.Trim();
        product.Price = request.Price;
        product.Station = request.Station;
        if (request.Id is null) db.Products.Add(product);
        await db.SaveChangesAsync(ct);
        await notifier.MenuChangedAsync(ct);
        return product.Id;
    }
}

internal sealed class SetProductAvailabilityHandler(IAppDbContext db, IRealtimeNotifier notifier)
    : IRequestHandler<SetProductAvailability, Unit>
{
    public async Task<Result<Unit>> Handle(SetProductAvailability request, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == request.Id && !p.IsArchived, ct);
        if (product is null) return Error.NotFound("El producto");
        product.IsAvailable = request.IsAvailable;
        await db.SaveChangesAsync(ct);
        await notifier.MenuChangedAsync(ct);
        return Unit.Value;
    }
}

internal sealed class ArchiveProductHandler(IAppDbContext db, IRealtimeNotifier notifier)
    : IRequestHandler<ArchiveProduct, Unit>
{
    public async Task<Result<Unit>> Handle(ArchiveProduct request, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == request.Id && !p.IsArchived, ct);
        if (product is null) return Error.NotFound("El producto");
        product.IsArchived = true;
        await db.SaveChangesAsync(ct);
        await notifier.MenuChangedAsync(ct);
        return Unit.Value;
    }
}
