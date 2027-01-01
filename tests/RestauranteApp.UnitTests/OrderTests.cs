using RestauranteApp.Domain.Entities;

namespace RestauranteApp.UnitTests;

public sealed class OrderTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<Station, int> Numbers = new() { [Station.Cocina] = 10, [Station.Bebidas] = 11 };

    private static Order NewOrder() => new() { Guests = 3, OpenedAt = Now };
    private static Product Dish(string name = "Mojarra", decimal price = 36000, Station station = Station.Cocina) =>
        new() { Name = name, Price = price, Station = station };

    [Fact]
    public void Enviar_separa_una_comanda_por_estacion_y_marca_la_adicion()
    {
        var order = NewOrder();
        order.AddItem(Dish(), 1, "Sin ensalada", 1, Now);
        order.AddItem(Dish("Agua", 5000, Station.Bebidas), 2, "", null, Now);

        var first = order.Send(Numbers, Now).Value;
        Assert.Equal(2, first.Count);
        Assert.All(first, t => Assert.False(t.IsAddition));

        order.AddItem(Dish("Patacones", 14000), 1, "", null, Now);
        var second = Assert.Single(order.Send(new Dictionary<Station, int> { [Station.Cocina] = 12 }, Now).Value);
        Assert.True(second.IsAddition);
        Assert.Equal(60000, order.Total);
    }

    [Fact]
    public void No_se_agrega_un_producto_agotado()
    {
        var product = Dish();
        product.IsAvailable = false;
        Assert.Equal("producto_agotado", NewOrder().AddItem(product, 1, "", null, Now).Error!.Code);
    }

    [Fact]
    public void Cambiar_el_precio_del_menu_no_altera_la_cuenta()
    {
        var order = NewOrder();
        var product = Dish();
        order.AddItem(product, 2, "", null, Now);
        product.Price = 99000;
        Assert.Equal(72000, order.Total);
    }

    [Fact]
    public void Un_producto_enviado_no_se_edita_y_al_anularlo_sale_del_total()
    {
        var order = NewOrder();
        var item = order.AddItem(Dish(), 1, "", null, Now).Value;
        order.Send(Numbers, Now);
        Assert.Equal("ya_enviado", order.ChangeDraft(item.Id, 5, "").Error!.Code);
        Assert.Equal("ya_enviado", order.RemoveDraft(item.Id).Error!.Code);
        Assert.True(order.Cancel(item.Id, "Se demoró").IsSuccess);
        Assert.Equal(0, order.Total);
    }

    [Fact]
    public void No_se_cierra_con_productos_en_cocina()
    {
        var order = NewOrder();
        var item = order.AddItem(Dish(), 1, "", null, Now).Value;
        Assert.Equal("hay_sin_enviar", order.RequestBill().Error!.Code);
        order.Send(Numbers, Now);
        Assert.Equal("hay_pendientes", order.Close(Now).Error!.Code);
        item.SetReady(true);
        order.Deliver(item.Id);
        Assert.True(order.Close(Now).IsSuccess);
        Assert.Equal(OrderStatus.Cerrada, order.Status);
        Assert.False(order.AddItem(Dish(), 1, "", null, Now).IsSuccess);
    }

    [Fact]
    public void Cinco_intentos_fallidos_bloquean_al_usuario()
    {
        var user = new User { Name = "Ana", Email = "ana@example.com" };
        for (var i = 0; i < User.MaxFailedLogins; i++) user.RegisterFailedLogin(Now);
        Assert.True(user.IsLocked(Now.AddMinutes(14)));
        Assert.False(user.IsLocked(Now.AddMinutes(16)));
    }
}
