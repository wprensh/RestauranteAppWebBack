using FluentValidation;
using Microsoft.EntityFrameworkCore;
using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Common;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features.Reports;

/// <summary>
/// Ventas y costos de un periodo. <paramref name="CostedSales"/> es la parte de las ventas con costo conocido:
/// la ganancia se calcula solo sobre ella, para no contar como ganancia un plato sin receta.
/// <paramref name="EstimatedSales"/> es la parte de <paramref name="CostedSales"/> que se vendió sin guardar su costo
/// y usa el de la receta actual.
/// </summary>
public sealed record ReportTotals(
    int Receipts, decimal Sales, decimal CostedSales, decimal EstimatedSales, decimal Cost, decimal Refunds, decimal Waste)
{
    public decimal Profit => CostedSales - Cost - Refunds - Waste;
}

/// <param name="Number">Día del mes, o mes del año en el reporte anual.</param>
public sealed record ReportPoint(int Number, ReportTotals Totals);
public sealed record ProductProfit(
    Guid ProductId, string Name, int Quantity, decimal Sales, decimal CostedSales, decimal EstimatedSales, decimal Cost)
{
    public decimal Profit => CostedSales - Cost;
}
public sealed record ProfitReport(
    int Year, int? Month, ReportTotals Totals, List<ReportPoint> Points, List<ProductProfit> Products);

/// <param name="Month">Nulo para todo el año.</param>
public sealed record GetProfitReport(int Year, int? Month) : IRequest<ProfitReport>;

internal sealed class GetProfitReportValidator : AbstractValidator<GetProfitReport>
{
    public GetProfitReportValidator()
    {
        RuleFor(x => x.Year).InclusiveBetween(2020, 2100).WithMessage("Elige un año válido.");
        RuleFor(x => x.Month!.Value).InclusiveBetween(1, 12).When(x => x.Month is not null)
            .WithMessage("Elige un mes válido.").OverridePropertyName("month");
    }
}

/// <summary>
/// Una cuenta pertenece al día en que se cierra, en la hora del restaurante. Las devoluciones y mermas
/// pertenecen al día en que se registran. Las propinas no son ventas y no entran.
/// </summary>
internal sealed class GetProfitReportHandler(IAppDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetProfitReport, ProfitReport>
{
    public async Task<Result<ProfitReport>> Handle(GetProfitReport request, CancellationToken ct)
    {
        var settings = await db.Tenants.AsNoTracking().Where(t => t.Id == tenant.TenantId)
            .Select(t => t.Settings).SingleAsync(ct);
        var zone = settings.TimeZone;
        var start = new DateTime(request.Year, request.Month ?? 1, 1);
        var (from, to) = (Utc(start, zone), Utc(request.Month is null ? start.AddYears(1) : start.AddMonths(1), zone));

        var closed = db.Orders.AsNoTracking()
            .Where(o => o.ReceiptNumber != null && o.ClosedAt >= from && o.ClosedAt < to);
        var recipes = db.RecipeLines.AsNoTracking()
            .Select(l => new { l.ProductId, Cost = l.Quantity * l.Item!.AverageCost })
            .GroupBy(l => l.ProductId).Select(g => new { ProductId = g.Key, Cost = g.Sum(l => l.Cost) });
        // Lo vendido antes de tener receta (o con ingredientes sin precio) usa el costo de la receta actual.
        // Solo se estima aquí: la venta guardada no se modifica.
        var costed =
            from o in closed
            join i in db.OrderItems.AsNoTracking() on o.Id equals i.OrderId
            where i.Status != ItemStatus.Anulado
            join r in recipes on i.ProductId equals r.ProductId into found
            from r in found.DefaultIfEmpty()
            let saved = i.UnitCost != null && i.UnitCost > 0
            select new
            {
                o.ClosedAt, i.ProductId, i.ProductName, i.Quantity, Sales = i.UnitPrice * i.Quantity, Estimated = !saved,
                UnitCost = saved ? i.UnitCost!.Value : Math.Round((decimal?)r.Cost ?? 0m, 2)
            };
        var sold = costed.Select(s => new
        {
            s.ClosedAt, s.ProductId, s.ProductName, s.Quantity, s.Sales, Cost = s.UnitCost * s.Quantity,
            CostedSales = s.UnitCost > 0 ? s.Sales : 0m, EstimatedSales = s.Estimated && s.UnitCost > 0 ? s.Sales : 0m
        });

        var products = (await sold.GroupBy(s => s.ProductId).Select(g => new
            {
                Id = g.Key, Name = g.Max(s => s.ProductName), Quantity = g.Sum(s => s.Quantity), Sales = g.Sum(s => s.Sales),
                CostedSales = g.Sum(s => s.CostedSales), EstimatedSales = g.Sum(s => s.EstimatedSales), Cost = g.Sum(s => s.Cost)
            }).ToListAsync(ct))
            .Select(p => new ProductProfit(p.Id, p.Name!, p.Quantity, p.Sales, p.CostedSales, p.EstimatedSales, p.Cost))
            .OrderByDescending(p => p.Profit).ThenByDescending(p => p.Sales).ToList();

        // Se agrupa por día local en la base; el reporte anual junta los días en memoria (máximo 366 filas).
        var sales = await sold.GroupBy(s => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(s.ClosedAt!.Value.UtcDateTime, zone).Date)
            .Select(g => new Row(g.Key, 0, g.Sum(s => s.Sales), g.Sum(s => s.CostedSales), g.Sum(s => s.EstimatedSales), g.Sum(s => s.Cost), 0, 0)).ToListAsync(ct);
        var receipts = await closed
            .GroupBy(o => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(o.ClosedAt!.Value.UtcDateTime, zone).Date)
            .Select(g => new Row(g.Key, g.Count(), 0, 0, 0, 0, 0, 0)).ToListAsync(ct);
        var refunds = await db.Refunds.AsNoTracking().Where(r => r.CreatedAt >= from && r.CreatedAt < to)
            .GroupBy(r => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.CreatedAt.UtcDateTime, zone).Date)
            .Select(g => new Row(g.Key, 0, 0, 0, 0, 0, g.Sum(r => r.Amount), 0)).ToListAsync(ct);
        var waste = await db.StockMovements.AsNoTracking()
            .Where(m => m.Kind == MovementKind.Merma && m.CreatedAt >= from && m.CreatedAt < to)
            .GroupBy(m => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(m.CreatedAt.UtcDateTime, zone).Date)
            .Select(g => new Row(g.Key, 0, 0, 0, 0, 0, 0, g.Sum(m => -m.Quantity * m.UnitCost))).ToListAsync(ct);

        List<Row> rows = [.. sales, .. receipts, .. refunds, .. waste];
        var byNumber = rows.ToLookup(r => request.Month is null ? r.Day.Month : r.Day.Day);
        var count = request.Month is { } month ? DateTime.DaysInMonth(request.Year, month) : 12;
        var points = Enumerable.Range(1, count).Select(n => new ReportPoint(n, Sum(byNumber[n]))).ToList();
        return new ProfitReport(request.Year, request.Month, Sum(rows), points, products);
    }

    private sealed record Row(
        DateTime Day, int Receipts, decimal Sales, decimal CostedSales, decimal EstimatedSales, decimal Cost, decimal Refunds, decimal Waste);

    private static ReportTotals Sum(IEnumerable<Row> source)
    {
        var rows = source.ToList();
        return new ReportTotals(rows.Sum(r => r.Receipts), rows.Sum(r => r.Sales), rows.Sum(r => r.CostedSales),
            rows.Sum(r => r.EstimatedSales), rows.Sum(r => r.Cost), rows.Sum(r => r.Refunds), Math.Round(rows.Sum(r => r.Waste), 2));
    }

    private static DateTimeOffset Utc(DateTime local, string zone) =>
        new(TimeZoneInfo.ConvertTimeToUtc(local, TimeZoneInfo.FindSystemTimeZoneById(zone)), TimeSpan.Zero);
}
