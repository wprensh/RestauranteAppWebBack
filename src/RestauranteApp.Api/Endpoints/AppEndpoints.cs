using RestauranteApp.Api.Http;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Application.Features.Cash;
using RestauranteApp.Application.Features.Floor;
using RestauranteApp.Application.Features.Inventory;
using RestauranteApp.Application.Features.Kitchen;
using RestauranteApp.Application.Features.Menu;
using RestauranteApp.Application.Features.Orders;
using RestauranteApp.Application.Features.Reports;
using RestauranteApp.Application.Features.Users;
using RestauranteApp.Domain.Entities;
using RestauranteApp.Infrastructure;

namespace RestauranteApp.Api.Endpoints;

public sealed record CategoryBody(string Name, int SortOrder);
public sealed record ProductBody(Guid CategoryId, string Name, string Description, decimal Price, Station Station);
public sealed record AvailabilityBody(bool IsAvailable);
public sealed record ZoneBody(string Name, int SortOrder);
public sealed record TableBody(Guid ZoneId, int Number, int Seats);
public sealed record UserBody(string Name, UserRole Role, bool IsActive);
public sealed record PasswordBody(string Password);
public sealed record AddItemBody(Guid ProductId, int Quantity, string? Notes, int? Seat);
public sealed record ChangeItemBody(int Quantity, string? Notes);
public sealed record CancelBody(string Reason, bool Restock);
public sealed record InventoryItemBody(string Name, decimal MinStock, decimal? ReferenceCost);
public sealed record RecipeBody(List<RecipeInput> Lines);
public sealed record ReadyBody(bool Ready);
public sealed record PaymentBody(
    Guid Id, PaymentMethod Method, decimal Amount, decimal Tip, decimal? Received, string? Reference);
public sealed record CloseShiftBody(decimal CountedCash, string? Reason);

internal static class AppEndpoints
{
    public static void MapApp(this IEndpointRouteBuilder api)
    {
        MapMenu(api);
        MapFloor(api);
        MapUsers(api);
        MapOrders(api);
        MapKitchen(api);
        MapCash(api);
        MapInventory(api);

        // Muestra costos y ganancias: solo administración.
        api.MapGet("/reports/profit", async (int year, int? month, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new GetProfitReport(year, month), ct)).ToHttp()).WithTags("Reportes").RequireAuthorization(Policies.Admin);
    }

    private static void MapInventory(IEndpointRouteBuilder api)
    {
        var recipe = api.MapGroup("/menu/products/{id:guid}/recipe").WithTags("Inventario").RequireAuthorization(Policies.Admin);
        recipe.MapGet("/", async (Guid id, IDispatcher d, CancellationToken ct) => (await d.Send(new GetRecipe(id), ct)).ToHttp());
        recipe.MapPut("/", async (Guid id, RecipeBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SaveRecipe(id, b.Lines), ct)).ToHttp());

        // Consultar: administración, caja y cocina. Merma: también cocina. Todo lo demás, solo administración.
        var g = api.MapGroup("/inventory").WithTags("Inventario").RequireAuthorization(Policies.Availability);
        g.MapGet("/", async (IDispatcher d, CancellationToken ct) => (await d.Send(new ListInventory(), ct)).ToHttp());
        g.MapGet("/items/{id:guid}/movements", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ListStockMovements(id), ct)).ToHttp());
        g.MapPost("/waste", async (RegisterWaste b, IDispatcher d, CancellationToken ct) => (await d.Send(b, ct)).ToHttp())
            .RequireAuthorization(Policies.Waste);
        g.MapPost("/counts", async (RegisterCount b, IDispatcher d, CancellationToken ct) => (await d.Send(b, ct)).ToHttp())
            .RequireAuthorization(Policies.Admin);
        g.MapPost("/purchases", async (RegisterPurchase b, IDispatcher d, CancellationToken ct) => (await d.Send(b, ct)).ToHttp())
            .RequireAuthorization(Policies.Admin);
        g.MapPost("/items", async (CreateInventoryItem b, IDispatcher d, CancellationToken ct) => (await d.Send(b, ct)).ToCreated())
            .RequireAuthorization(Policies.Admin);
        g.MapPut("/items/{id:guid}", async (Guid id, InventoryItemBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new UpdateInventoryItem(id, b.Name, b.MinStock, b.ReferenceCost), ct)).ToHttp()).RequireAuthorization(Policies.Admin);
        g.MapDelete("/items/{id:guid}", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ArchiveInventoryItem(id), ct)).ToHttp()).RequireAuthorization(Policies.Admin);
    }

    private static void MapCash(IEndpointRouteBuilder api)
    {
        api.MapPost("/orders/{id:guid}/payments", async (Guid id, PaymentBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new PayOrder(id, b.Id, b.Method, b.Amount, b.Tip, b.Received, b.Reference), ct)).ToHttp())
            .WithTags("Caja").RequireAuthorization(Policies.Cash);

        var g = api.MapGroup("/cash").WithTags("Caja").RequireAuthorization(Policies.Cash);
        g.MapGet("/current", async (IDispatcher d, CancellationToken ct) => (await d.Send(new GetCurrentShift(), ct)).ToHttp());
        g.MapGet("/shifts", async (DateTimeOffset from, DateTimeOffset to, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ListShifts(from, to), ct)).ToHttp());
        g.MapGet("/shifts/{id:guid}", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new GetShift(id), ct)).ToHttp());
        g.MapGet("/report", async (DateTimeOffset from, DateTimeOffset to, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new GetCashReport(from, to), ct)).ToHttp());
        g.MapPost("/shifts", async (OpenShift b, IDispatcher d, CancellationToken ct) => (await d.Send(b, ct)).ToCreated());
        g.MapPost("/shifts/{id:guid}/close", async (Guid id, CloseShiftBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new CloseShift(id, b.CountedCash, b.Reason), ct)).ToHttp());
        g.MapPost("/movements", async (AddCashMovement b, IDispatcher d, CancellationToken ct) => (await d.Send(b, ct)).ToHttp());
        // La devolución saca dinero de una venta ya cerrada: solo administración.
        g.MapPost("/refunds", async (RefundPayment b, IDispatcher d, CancellationToken ct) => (await d.Send(b, ct)).ToHttp())
            .RequireAuthorization(Policies.Admin);
    }

    private static void MapMenu(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/menu").WithTags("Menú").RequireAuthorization();
        g.MapGet("/", async (IDispatcher d, CancellationToken ct) => (await d.Send(new GetMenu(), ct)).ToHttp());
        g.MapPost("/categories", async (CategoryBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SaveCategory(null, b.Name, b.SortOrder), ct)).ToCreated())
            .RequireAuthorization(Policies.Admin);
        g.MapPut("/categories/{id:guid}", async (Guid id, CategoryBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SaveCategory(id, b.Name, b.SortOrder), ct)).ToHttp()).RequireAuthorization(Policies.Admin);
        g.MapPost("/products", async (ProductBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SaveProduct(null, b.CategoryId, b.Name, b.Description, b.Price, b.Station), ct)).ToCreated())
            .RequireAuthorization(Policies.Admin);
        g.MapPut("/products/{id:guid}", async (Guid id, ProductBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SaveProduct(id, b.CategoryId, b.Name, b.Description, b.Price, b.Station), ct)).ToHttp())
            .RequireAuthorization(Policies.Admin);
        g.MapPut("/products/{id:guid}/availability", async (Guid id, AvailabilityBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SetProductAvailability(id, b.IsAvailable), ct)).ToHttp())
            .RequireAuthorization(Policies.Availability);
        g.MapDelete("/products/{id:guid}", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ArchiveProduct(id), ct)).ToHttp()).RequireAuthorization(Policies.Admin);
    }

    private static void MapFloor(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/floor").WithTags("Mesas").RequireAuthorization();
        g.MapGet("/", async (IDispatcher d, CancellationToken ct) => (await d.Send(new GetFloor(), ct)).ToHttp());
        g.MapPost("/zones", async (ZoneBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SaveZone(null, b.Name, b.SortOrder), ct)).ToCreated()).RequireAuthorization(Policies.Admin);
        g.MapPut("/zones/{id:guid}", async (Guid id, ZoneBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SaveZone(id, b.Name, b.SortOrder), ct)).ToHttp()).RequireAuthorization(Policies.Admin);
        g.MapPost("/tables", async (TableBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SaveTable(null, b.ZoneId, b.Number, b.Seats), ct)).ToCreated())
            .RequireAuthorization(Policies.Admin);
        g.MapPut("/tables/{id:guid}", async (Guid id, TableBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SaveTable(id, b.ZoneId, b.Number, b.Seats), ct)).ToHttp())
            .RequireAuthorization(Policies.Admin);
        g.MapDelete("/tables/{id:guid}", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ArchiveTable(id), ct)).ToHttp()).RequireAuthorization(Policies.Admin);
    }

    private static void MapUsers(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/users").WithTags("Usuarios").RequireAuthorization(Policies.Admin);
        g.MapGet("/", async (IDispatcher d, CancellationToken ct) => (await d.Send(new ListUsers(), ct)).ToHttp());
        g.MapPost("/", async (CreateUser b, IDispatcher d, CancellationToken ct) => (await d.Send(b, ct)).ToHttp());
        g.MapPut("/{id:guid}", async (Guid id, UserBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new UpdateUser(id, b.Name, b.Role, b.IsActive), ct)).ToHttp());
        g.MapPut("/{id:guid}/password", async (Guid id, PasswordBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ResetPassword(id, b.Password), ct)).ToHttp());
    }

    private static void MapOrders(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/orders").WithTags("Pedidos").RequireAuthorization(Policies.Service);
        g.MapPost("/", async (OpenOrder b, IDispatcher d, CancellationToken ct) => (await d.Send(b, ct)).ToCreated());
        g.MapGet("/{id:guid}", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new GetOrder(id), ct)).ToHttp());
        g.MapPost("/{id:guid}/items", async (Guid id, AddItemBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new AddOrderItem(id, b.ProductId, b.Quantity, b.Notes, b.Seat), ct)).ToCreated());
        g.MapPut("/{id:guid}/items/{itemId:guid}", async (Guid id, Guid itemId, ChangeItemBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ChangeOrderItem(id, itemId, b.Quantity, b.Notes), ct)).ToHttp());
        g.MapDelete("/{id:guid}/items/{itemId:guid}", async (Guid id, Guid itemId, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new RemoveOrderItem(id, itemId), ct)).ToHttp());
        g.MapPost("/{id:guid}/items/{itemId:guid}/deliver", async (Guid id, Guid itemId, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new DeliverOrderItem(id, itemId), ct)).ToHttp());
        g.MapPost("/{id:guid}/items/{itemId:guid}/cancel", async (Guid id, Guid itemId, CancelBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new CancelOrderItem(id, itemId, b.Reason, b.Restock), ct)).ToHttp()).RequireAuthorization(Policies.Cash);
        g.MapPost("/{id:guid}/send", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SendOrder(id), ct)).ToHttp());
        g.MapPost("/{id:guid}/bill", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new RequestBill(id), ct)).ToHttp());
        g.MapPost("/{id:guid}/close", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new CloseOrder(id), ct)).ToHttp());
    }

    private static void MapKitchen(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/kitchen").WithTags("Cocina").RequireAuthorization(Policies.Kitchen);
        g.MapGet("/tickets", async (Station station, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new GetTickets(station), ct)).ToHttp());
        g.MapPut("/items/{itemId:guid}", async (Guid itemId, ReadyBody b, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SetTicketItemReady(itemId, b.Ready), ct)).ToHttp());
        g.MapPost("/tickets/{id:guid}/ready", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new SetTicketReady(id), ct)).ToHttp());
    }
}
