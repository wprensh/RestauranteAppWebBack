using RestauranteApp.Application.Abstractions;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Application.Features;

/// <summary>Menú y mesas de ejemplo, opcionales al registrar un restaurante.</summary>
internal static class SampleData
{
    public static void Add(IAppDbContext db)
    {
        (string Category, Station Station, (string Name, string Description, decimal Price)[] Products)[] menu =
        [
            ("Entradas", Station.Cocina,
            [
                ("Patacones con suero", "Patacones crujientes con suero costeño", 14000),
                ("Arepa de huevo", "Recién hecha", 8000),
                ("Ceviche de camarón", "Con limón y cebolla morada", 28000)
            ]),
            ("Platos", Station.Cocina,
            [
                ("Cazuela de mariscos", "Crema de coco con camarón y mejillón", 42000),
                ("Mojarra frita", "Con ensalada y patacón", 36000),
                ("Arroz con camarón", "Arroz salteado, limón y cilantro", 34000)
            ]),
            ("Bebidas", Station.Bebidas,
            [
                ("Limonada de coco", "", 12000),
                ("Jugo de corozo", "", 9000),
                ("Agua", "", 5000)
            ])
        ];
        for (var i = 0; i < menu.Length; i++)
        {
            var category = new Category { Name = menu[i].Category, SortOrder = i };
            foreach (var p in menu[i].Products)
                category.Products.Add(new Product
                {
                    Name = p.Name, Description = p.Description, Price = p.Price, Station = menu[i].Station
                });
            db.Categories.Add(category);
        }

        int[] seats = [2, 4, 4, 2, 6, 2, 4, 4];
        var zone = new Zone { Name = "Salón" };
        for (var i = 0; i < seats.Length; i++)
            zone.Tables.Add(new DiningTable { Number = i + 1, Seats = seats[i] });
        db.Zones.Add(zone);
    }
}
