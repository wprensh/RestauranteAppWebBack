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
        Assert.Equal("hay_pendientes", order.Close(1, Now).Error!.Code);
        item.SetReady(true);
        order.Deliver(item.Id);
        Assert.Equal("falta_pagar", order.Close(1, Now).Error!.Code);
        Assert.True(order.Pay(36000, 1, Now).IsSuccess);
        Assert.Equal(OrderStatus.Cerrada, order.Status);
        Assert.False(order.AddItem(Dish(), 1, "", null, Now).IsSuccess);
    }

    private static (Order Order, OrderItem Item) ReadyOrder(decimal price)
    {
        var order = NewOrder();
        var item = order.AddItem(Dish(price: price), 1, "", null, Now).Value;
        order.Send(Numbers, Now);
        item.SetReady(true);
        return (order, item);
    }

    [Fact]
    public void La_cuenta_se_cierra_con_el_ultimo_pago_y_no_antes()
    {
        var (order, item) = ReadyOrder(50000);
        Assert.Equal("pago_excesivo", order.Pay(50001, 7, Now).Error!.Code);
        Assert.True(order.Pay(20000, null, Now).IsSuccess);
        Assert.True(order.IsOpen);
        Assert.Equal(30000, order.Balance);
        Assert.Equal("ya_pagado", order.Cancel(item.Id, "Cambio de idea").Error!.Code);
        Assert.True(order.Pay(30000, 7, Now).IsSuccess);
        Assert.Equal((OrderStatus.Cerrada, 7), (order.Status, order.ReceiptNumber));
        Assert.Equal("cuenta_cerrada", order.Pay(1, 8, Now).Error!.Code);
    }

    [Fact]
    public void Pagada_con_platos_en_cocina_espera_para_cerrarse()
    {
        var order = NewOrder();
        var item = order.AddItem(Dish(), 1, "", null, Now).Value;
        Assert.Equal("hay_sin_enviar", order.Pay(36000, 1, Now).Error!.Code);
        order.Send(Numbers, Now);
        Assert.True(order.Pay(36000, 1, Now).IsSuccess);
        Assert.True(order.IsOpen);
        item.SetReady(true);
        Assert.True(order.Close(1, Now).IsSuccess);
    }

    [Fact]
    public void El_turno_exige_motivo_si_el_conteo_no_coincide_y_no_se_cierra_dos_veces()
    {
        var shift = new CashShift { OpeningCash = 100000, OpenedAt = Now };
        Assert.Equal("falta_motivo", shift.Close(100000, 96000, " ", Guid.NewGuid(), Now).Error!.Code);
        Assert.True(shift.Close(100000, 96000, "Faltó cambio", Guid.NewGuid(), Now).IsSuccess);
        Assert.Equal("turno_cerrado", shift.Close(100000, 100000, null, Guid.NewGuid(), Now).Error!.Code);
    }

    [Fact]
    public void No_se_devuelve_mas_de_lo_pagado()
    {
        var payment = new Payment { Amount = 30000, Tip = 3000 };
        Assert.True(payment.Refund(Guid.NewGuid(), Guid.NewGuid(), 20000, "Plato frío", Guid.NewGuid(), Now).IsSuccess);
        Assert.Equal("devolucion_excesiva",
            payment.Refund(Guid.NewGuid(), Guid.NewGuid(), 10001, "Otra", Guid.NewGuid(), Now).Error!.Code);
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
