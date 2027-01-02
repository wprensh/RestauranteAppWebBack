using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace RestauranteApp.IntegrationTests;

/// <summary>
/// API real contra PostgreSQL real. Necesita TEST_DB (superusuario) y el rol de db/01-app-role.sql.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    private static readonly string Admin = Environment.GetEnvironmentVariable("TEST_DB")
        ?? "Host=localhost;Database=restaurante;Username=postgres;Password=solo-desarrollo";

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public static string AppConnection => new NpgsqlConnectionStringBuilder(Admin)
    {
        Username = "restaurante_app", Password = "solo-desarrollo"
    }.ConnectionString;

    public Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Development");
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", AppConnection);
        Environment.SetEnvironmentVariable("ConnectionStrings__Migrations", Admin);
        Environment.SetEnvironmentVariable("RateLimits__LoginPerMinute", "1000");
        Environment.SetEnvironmentVariable("RateLimits__RegisterPerHour", "1000");
        Factory = new WebApplicationFactory<Program>();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await Factory.DisposeAsync();

    public async Task<TenantClient> RegisterAsync()
    {
        var slug = "t" + Guid.NewGuid().ToString("N")[..12];
        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            restaurantName = "Prueba " + slug, slug, adminName = "Admin", email = "admin@example.com",
            password = "clave-de-prueba", loadSample = true
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        client.DefaultRequestHeaders.Add("X-Tenant-ID", slug);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", JsonDocument.Parse(body).RootElement.GetProperty("accessToken").GetString());
        return new TenantClient(slug, client);
    }
}

public sealed record TenantClient(string Slug, HttpClient Http)
{
    public async Task<JsonElement> GetAsync(string path)
    {
        var response = await Http.GetAsync("/api/v1" + path);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    public async Task<JsonElement> PostAsync(string path, object? body, HttpStatusCode expected)
    {
        var response = await Http.PostAsJsonAsync("/api/v1" + path, body ?? new { });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{path}: {(int)response.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }
}

public sealed class ApiTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static JsonElement Product(JsonElement menu, string name) => menu.EnumerateArray()
        .SelectMany(c => c.GetProperty("products").EnumerateArray()).Single(p => p.GetProperty("name").GetString() == name);

    private static string Id(JsonElement e) => e.GetProperty("id").GetString()!;

    private static async Task<string> OpenTable(TenantClient t, int index = 0)
    {
        var table = (await t.GetAsync("/floor"))[0].GetProperty("tables")[index];
        return Id(await t.PostAsync("/orders", new { tableId = Id(table), guests = 2 }, HttpStatusCode.Created));
    }

    [Fact]
    public async Task Un_restaurante_no_ve_ni_modifica_datos_de_otro()
    {
        var a = await api.RegisterAsync();
        var b = await api.RegisterAsync();
        var orderA = await OpenTable(a);
        var productA = Id(Product(await a.GetAsync("/menu"), "Agua"));
        var tableA = Id((await a.GetAsync("/floor"))[0].GetProperty("tables")[1]);

        Assert.Equal(HttpStatusCode.NotFound, (await b.Http.GetAsync($"/api/v1/orders/{orderA}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Http.DeleteAsync($"/api/v1/menu/products/{productA}")).StatusCode);
        await b.PostAsync("/orders", new { tableId = tableA, guests = 2 }, HttpStatusCode.NotFound);
        var orderB = await OpenTable(b);
        await b.PostAsync($"/orders/{orderB}/items", new { productId = productA, quantity = 1 }, HttpStatusCode.NotFound);
        Assert.Single((await b.GetAsync("/users")).EnumerateArray());
    }

    [Fact]
    public async Task Una_sesion_no_sirve_con_la_cabecera_de_otro_restaurante()
    {
        var a = await api.RegisterAsync();
        var b = await api.RegisterAsync();
        a.Http.DefaultRequestHeaders.Remove("X-Tenant-ID");
        a.Http.DefaultRequestHeaders.Add("X-Tenant-ID", b.Slug);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.Http.GetAsync("/api/v1/menu")).StatusCode);
    }

    [Fact]
    public async Task PostgreSQL_bloquea_el_cruce_aunque_la_aplicacion_olvide_el_filtro()
    {
        var a = await api.RegisterAsync();
        var b = await api.RegisterAsync();
        await using var connection = new NpgsqlConnection(ApiFixture.AppConnection);
        await connection.OpenAsync();

        async Task<object?> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        var idA = (Guid)(await Scalar($"SELECT id FROM tenants WHERE slug = '{a.Slug}'"))!;
        var idB = (Guid)(await Scalar($"SELECT id FROM tenants WHERE slug = '{b.Slug}'"))!;
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM products"));

        await Scalar($"SELECT set_config('app.tenant_id', '{idA}', false)");
        Assert.Equal(9L, await Scalar("SELECT count(*) FROM products"));
        Assert.Equal(0L, await Scalar($"SELECT count(*) FROM products WHERE tenant_id = '{idB}'"));
        var error = await Assert.ThrowsAsync<PostgresException>(() => Scalar(
            $"INSERT INTO zones (id, tenant_id, name, sort_order) VALUES (gen_random_uuid(), '{idB}', 'x', 0)"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);

        // Toda tabla con tenant_id debe tener RLS: falla si alguien agrega una y lo olvida.
        Assert.Equal(0L, await Scalar("""
            SELECT count(*) FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id'
            WHERE c.relkind = 'r' AND c.relnamespace = 'public'::regnamespace AND NOT c.relrowsecurity
            """));
    }

    [Fact]
    public async Task El_pedido_llega_a_cocina_vuelve_listo_y_se_cierra()
    {
        var t = await api.RegisterAsync();
        var menu = await t.GetAsync("/menu");
        var order = await OpenTable(t);
        await t.PostAsync($"/orders/{order}/items",
            new { productId = Id(Product(menu, "Mojarra frita")), quantity = 1, notes = "Sin ensalada", seat = 1 },
            HttpStatusCode.Created);
        await t.PostAsync($"/orders/{order}/items",
            new { productId = Id(Product(menu, "Agua")), quantity = 2 }, HttpStatusCode.Created);

        var numbers = await t.PostAsync($"/orders/{order}/send", null, HttpStatusCode.OK);
        Assert.Equal([1, 2], numbers.EnumerateArray().Select(n => n.GetInt32()));
        await t.PostAsync($"/orders/{order}/send", null, HttpStatusCode.Conflict);

        foreach (var station in new[] { "Cocina", "Bebidas" })
        {
            var ticket = Assert.Single((await t.GetAsync($"/kitchen/tickets?station={station}")).EnumerateArray());
            await t.PostAsync($"/kitchen/tickets/{Id(ticket)}/ready", null, HttpStatusCode.NoContent);
        }
        var detail = await t.GetAsync($"/orders/{order}");
        Assert.Equal(46000, detail.GetProperty("total").GetDecimal());
        foreach (var item in detail.GetProperty("items").EnumerateArray())
            await t.PostAsync($"/orders/{order}/items/{Id(item)}/deliver", null, HttpStatusCode.NoContent);

        Assert.Empty((await t.GetAsync("/kitchen/tickets?station=Cocina")).EnumerateArray());
        await t.PostAsync($"/orders/{order}/bill", null, HttpStatusCode.NoContent);
        await t.PostAsync($"/orders/{order}/close", null, HttpStatusCode.Conflict);
        await t.PostAsync($"/orders/{order}/payments", Pay(46000), HttpStatusCode.Conflict); // caja cerrada
        await t.PostAsync("/cash/shifts", new { openingCash = 0 }, HttpStatusCode.Created);
        await t.PostAsync($"/orders/{order}/payments", Pay(46000), HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null,
            (await t.GetAsync("/floor"))[0].GetProperty("tables")[0].GetProperty("order").ValueKind);
    }

    private static object Pay(decimal amount, string method = "Efectivo", decimal tip = 0, decimal? received = null, Guid? id = null) =>
        new { id = id ?? Guid.NewGuid(), method, amount, tip, received };

    /// <summary>Mesa con una mojarra (36.000) lista para entregar.</summary>
    private static async Task<string> ServedOrder(TenantClient t, int table = 0)
    {
        var product = Id(Product(await t.GetAsync("/menu"), "Mojarra frita"));
        var order = await OpenTable(t, table);
        await t.PostAsync($"/orders/{order}/items", new { productId = product, quantity = 1 }, HttpStatusCode.Created);
        await t.PostAsync($"/orders/{order}/send", null, HttpStatusCode.OK);
        foreach (var ticket in (await t.GetAsync("/kitchen/tickets?station=Cocina")).EnumerateArray())
            if (ticket.GetProperty("items")[0].GetProperty("status").GetString() == "EnCocina")
                await t.PostAsync($"/kitchen/tickets/{Id(ticket)}/ready", null, HttpStatusCode.NoContent);
        return order;
    }

    private static async Task<JsonElement> Shift(TenantClient t) => (await t.GetAsync("/cash/current")).GetProperty("shift");

    [Fact]
    public async Task La_caja_cuadra_con_pagos_divididos_propina_movimientos_y_devolucion()
    {
        var t = await api.RegisterAsync();
        var shift = Id(await t.PostAsync("/cash/shifts", new { openingCash = 200000 }, HttpStatusCode.Created));
        await t.PostAsync("/cash/shifts", new { openingCash = 1 }, HttpStatusCode.Conflict);
        var order = await ServedOrder(t);

        await t.PostAsync($"/orders/{order}/payments", Pay(20000, tip: 2000, received: 21000), HttpStatusCode.BadRequest);
        var cash = Pay(20000, tip: 2000, received: 50000);
        var first = await t.PostAsync($"/orders/{order}/payments", cash, HttpStatusCode.OK);
        Assert.Equal(28000, first.GetProperty("change").GetDecimal());
        Assert.False(first.GetProperty("orderClosed").GetBoolean());
        // La misma petición repetida no cobra de nuevo.
        Assert.Equal(16000, (await t.PostAsync($"/orders/{order}/payments", cash, HttpStatusCode.OK)).GetProperty("balance").GetDecimal());
        await t.PostAsync($"/orders/{order}/payments", Pay(16001), HttpStatusCode.Conflict);
        var last = await t.PostAsync($"/orders/{order}/payments", Pay(16000, "Tarjeta"), HttpStatusCode.OK);
        Assert.Equal(1, last.GetProperty("receiptNumber").GetInt32());

        await t.PostAsync("/cash/movements", new { id = Guid.NewGuid(), isIncome = true, amount = 10000, reason = "Cambio" }, HttpStatusCode.NoContent);
        await t.PostAsync("/cash/movements", new { id = Guid.NewGuid(), isIncome = false, amount = 30000, reason = "Hielo" }, HttpStatusCode.NoContent);
        await t.PostAsync("/cash/movements", new { id = Guid.NewGuid(), isIncome = false, amount = 9999999, reason = "x" }, HttpStatusCode.Conflict);
        var payment = Id((await t.GetAsync($"/orders/{order}")).GetProperty("payments")[0]);
        await t.PostAsync("/cash/refunds", new { id = Guid.NewGuid(), paymentId = payment, amount = 5000, reason = "Plato frío" }, HttpStatusCode.NoContent);
        await t.PostAsync("/cash/refunds", new { id = Guid.NewGuid(), paymentId = payment, amount = 15001, reason = "x" }, HttpStatusCode.Conflict);

        // 200.000 + 20.000 + 2.000 de propina + 10.000 - 30.000 - 5.000
        Assert.Equal(197000, (await Shift(t)).GetProperty("expectedCash").GetDecimal());
        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(-1).ToString("O"));
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(1).ToString("O"));
        var report = await t.GetAsync($"/cash/report?from={from}&to={to}");
        Assert.Equal(1, report.GetProperty("receipts").GetInt32());
        Assert.Equal(36000, report.GetProperty("methods").EnumerateArray().Sum(m => m.GetProperty("sales").GetDecimal()));
        Assert.Equal(5000, report.GetProperty("sales")[0].GetProperty("refunded").GetDecimal());

        await t.PostAsync($"/cash/shifts/{shift}/close", new { countedCash = 196000 }, HttpStatusCode.BadRequest);
        await t.PostAsync($"/cash/shifts/{shift}/close", new { countedCash = 196000, reason = "Faltó cambio" }, HttpStatusCode.NoContent);
        await t.PostAsync($"/cash/shifts/{shift}/close", new { countedCash = 197000 }, HttpStatusCode.Conflict);
        Assert.Equal(JsonValueKind.Null, (await Shift(t)).ValueKind);
        Assert.Equal(-1000, (await t.GetAsync($"/cash/shifts?from={from}&to={to}"))[0].GetProperty("difference").GetDecimal());
    }

    [Fact]
    public async Task Dos_cobros_simultaneos_no_pagan_dos_veces_la_cuenta()
    {
        var t = await api.RegisterAsync();
        await t.PostAsync("/cash/shifts", new { openingCash = 0 }, HttpStatusCode.Created);
        var order = await ServedOrder(t);
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            t.Http.PostAsJsonAsync($"/api/v1/orders/{order}/payments", Pay(36000))));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(responses.Where(r => !r.IsSuccessStatusCode), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(36000, (await Shift(t)).GetProperty("expectedCash").GetDecimal());
    }

    [Fact]
    public async Task La_caja_de_un_restaurante_no_se_ve_desde_otro()
    {
        var a = await api.RegisterAsync();
        var b = await api.RegisterAsync();
        var shift = Id(await a.PostAsync("/cash/shifts", new { openingCash = 70000 }, HttpStatusCode.Created));
        var order = await ServedOrder(a);
        await b.PostAsync("/cash/shifts", new { openingCash = 0 }, HttpStatusCode.Created);

        Assert.Equal(HttpStatusCode.NotFound, (await b.Http.GetAsync($"/api/v1/cash/shifts/{shift}")).StatusCode);
        await b.PostAsync($"/cash/shifts/{shift}/close", new { countedCash = 70000 }, HttpStatusCode.NotFound);
        await b.PostAsync($"/orders/{order}/payments", Pay(36000), HttpStatusCode.NotFound);
        await a.PostAsync($"/orders/{order}/payments", Pay(36000), HttpStatusCode.OK);
        var payment = Id((await a.GetAsync($"/orders/{order}")).GetProperty("payments")[0]);
        await b.PostAsync("/cash/refunds", new { id = Guid.NewGuid(), paymentId = payment, amount = 1, reason = "x" }, HttpStatusCode.NotFound);
        Assert.Equal(0, (await Shift(b)).GetProperty("expectedCash").GetDecimal());
    }

    private static async Task<string> Ingredient(TenantClient t, string name, decimal stock, decimal value, string unit = "Gramo") =>
        Id(await t.PostAsync("/inventory/items",
            new { name, unit, minStock = 0, openingStock = stock, openingValue = value }, HttpStatusCode.Created));

    private static async Task SetRecipe(TenantClient t, string product, params (string Item, decimal Quantity)[] lines) =>
        Assert.Equal(HttpStatusCode.NoContent, (await t.Http.PutAsJsonAsync($"/api/v1/menu/products/{product}/recipe",
            new { lines = lines.Select(l => new { itemId = l.Item, quantity = l.Quantity }) })).StatusCode);

    private static async Task<JsonElement> Stock(TenantClient t, string item) =>
        (await t.GetAsync("/inventory")).EnumerateArray().Single(i => Id(i) == item);

    private static async Task<string> Draft(TenantClient t, string order, string product, int quantity) =>
        Id(await t.PostAsync($"/orders/{order}/items", new { productId = product, quantity }, HttpStatusCode.Created));

    [Fact]
    public async Task La_receta_descuenta_al_enviar_limita_porciones_y_la_anulacion_devuelve_o_registra_merma()
    {
        var t = await api.RegisterAsync();
        var shrimp = await Ingredient(t, "Camarón", 1000, 38000);
        var dish = Id(Product(await t.GetAsync("/menu"), "Cazuela de mariscos"));
        await SetRecipe(t, dish, (shrimp, 150));
        Assert.Equal(6, Product(await t.GetAsync("/menu"), "Cazuela de mariscos").GetProperty("portions").GetInt32());

        var order = await OpenTable(t);
        var first = await Draft(t, order, dish, 2);
        Assert.Equal(1000, (await Stock(t, shrimp)).GetProperty("stock").GetDecimal()); // un borrador no descuenta
        await t.PostAsync($"/orders/{order}/send", null, HttpStatusCode.OK);
        Assert.Equal(700, (await Stock(t, shrimp)).GetProperty("stock").GetDecimal());

        // No alcanza: el envío completo se rechaza y no cambia nada.
        var second = await Draft(t, order, dish, 5);
        var error = await t.PostAsync($"/orders/{order}/send", null, HttpStatusCode.Conflict);
        Assert.Contains("Camarón", error.GetProperty("title").GetString());
        Assert.Equal(700, (await Stock(t, shrimp)).GetProperty("stock").GetDecimal());
        Assert.Single((await t.GetAsync("/kitchen/tickets?station=Cocina")).EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await t.Http.PutAsJsonAsync(
            $"/api/v1/orders/{order}/items/{second}", new { quantity = 1, notes = "" })).StatusCode);
        await t.PostAsync($"/orders/{order}/send", null, HttpStatusCode.OK);
        Assert.Equal(550, (await Stock(t, shrimp)).GetProperty("stock").GetDecimal());

        await t.PostAsync($"/orders/{order}/items/{first}/cancel", new { reason = "Error", restock = true }, HttpStatusCode.NoContent);
        Assert.Equal(850, (await Stock(t, shrimp)).GetProperty("stock").GetDecimal());
        await t.PostAsync($"/orders/{order}/items/{second}/cancel", new { reason = "Se quemó", restock = false }, HttpStatusCode.NoContent);
        Assert.Equal(850, (await Stock(t, shrimp)).GetProperty("stock").GetDecimal());

        var movements = (await t.GetAsync($"/inventory/items/{shrimp}/movements")).EnumerateArray().ToList();
        Assert.Equal(850, movements.Sum(m => m.GetProperty("quantity").GetDecimal()));
        Assert.Contains(movements, m => m.GetProperty("kind").GetString() == "Merma" && m.GetProperty("quantity").GetDecimal() == -150);
    }

    [Fact]
    public async Task Compras_conteo_y_merma_mantienen_el_costo_promedio()
    {
        var t = await api.RegisterAsync();
        var shrimp = await Ingredient(t, "Camarón", 1000, 30000); // 30 por gramo
        var purchase = new { id = Guid.NewGuid(), supplier = "Mercado", lines = new[] { new { itemId = shrimp, quantity = 1000, totalCost = 50000 } } };
        await t.PostAsync("/inventory/purchases", purchase, HttpStatusCode.NoContent);
        await t.PostAsync("/inventory/purchases", purchase, HttpStatusCode.NoContent); // repetida: no suma dos veces
        var item = await Stock(t, shrimp);
        Assert.Equal((2000m, 40m), (item.GetProperty("stock").GetDecimal(), item.GetProperty("averageCost").GetDecimal()));

        await t.PostAsync("/inventory/waste", new { id = Guid.NewGuid(), itemId = shrimp, quantity = 2001, reason = "Dañado" }, HttpStatusCode.Conflict);
        await t.PostAsync("/inventory/waste", new { id = Guid.NewGuid(), itemId = shrimp, quantity = 250, reason = "Dañado" }, HttpStatusCode.NoContent);
        await t.PostAsync("/inventory/counts", new { id = Guid.NewGuid(), itemId = shrimp, counted = 1700 }, HttpStatusCode.NoContent);
        item = await Stock(t, shrimp);
        Assert.Equal((1700m, 40m), (item.GetProperty("stock").GetDecimal(), item.GetProperty("averageCost").GetDecimal()));

        await SetRecipe(t, Id(Product(await t.GetAsync("/menu"), "Agua")), (shrimp, 1));
        Assert.Equal(HttpStatusCode.Conflict, (await t.Http.DeleteAsync($"/api/v1/inventory/items/{shrimp}")).StatusCode);
    }

    [Fact]
    public async Task Comandas_simultaneas_no_gastan_el_mismo_ingrediente()
    {
        var t = await api.RegisterAsync();
        var (rice, shrimp) = (await Ingredient(t, "Arroz", 300, 1500), await Ingredient(t, "Camarón", 10000, 1));
        var menu = await t.GetAsync("/menu");
        var (a, b) = (Id(Product(menu, "Cazuela de mariscos")), Id(Product(menu, "Arroz con camarón")));
        await SetRecipe(t, a, (rice, 100), (shrimp, 10));
        await SetRecipe(t, b, (shrimp, 10), (rice, 100));
        var orders = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            orders.Add(await OpenTable(t, i));
            await Draft(t, orders[i], i % 2 == 0 ? a : b, 1);
        }
        var responses = await Task.WhenAll(orders.Select(o => t.Http.PostAsJsonAsync($"/api/v1/orders/{o}/send", new { })));
        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(0, (await Stock(t, rice)).GetProperty("stock").GetDecimal());
        Assert.Equal(9970, (await Stock(t, shrimp)).GetProperty("stock").GetDecimal());
    }

    [Fact]
    public async Task Un_ingrediente_sin_contar_da_costo_pero_no_limita_hasta_el_primer_conteo()
    {
        var t = await api.RegisterAsync();
        var shrimp = Id(await t.PostAsync("/inventory/items",
            new { name = "Camarón", unit = "Gramo", minStock = 0, openingValue = 0 }, HttpStatusCode.Created));
        Assert.Equal(HttpStatusCode.NoContent, (await t.Http.PutAsJsonAsync($"/api/v1/inventory/items/{shrimp}",
            new { name = "Camarón", minStock = 0, referenceCost = 32 })).StatusCode);
        var dish = Id(Product(await t.GetAsync("/menu"), "Cazuela de mariscos"));
        await SetRecipe(t, dish, (shrimp, 120));
        var product = Product(await t.GetAsync("/menu"), "Cazuela de mariscos");
        Assert.True(product.GetProperty("hasRecipe").GetBoolean());
        Assert.Equal(JsonValueKind.Null, product.GetProperty("portions").ValueKind);

        var order = await OpenTable(t);
        await Draft(t, order, dish, 3);
        await t.PostAsync($"/orders/{order}/send", null, HttpStatusCode.OK);
        var item = await Stock(t, shrimp);
        Assert.Equal((0m, 32m, false), (item.GetProperty("stock").GetDecimal(),
            item.GetProperty("averageCost").GetDecimal(), item.GetProperty("isTracked").GetBoolean()));
        Assert.Empty((await t.GetAsync($"/inventory/items/{shrimp}/movements")).EnumerateArray());
        await t.PostAsync("/inventory/waste", new { id = Guid.NewGuid(), itemId = shrimp, quantity = 1, reason = "x" }, HttpStatusCode.Conflict);

        await t.PostAsync("/inventory/counts", new { id = Guid.NewGuid(), itemId = shrimp, counted = 250 }, HttpStatusCode.NoContent);
        Assert.Equal(2, Product(await t.GetAsync("/menu"), "Cazuela de mariscos").GetProperty("portions").GetInt32());
        await Draft(t, order, dish, 3);
        await t.PostAsync($"/orders/{order}/send", null, HttpStatusCode.Conflict);

        // Con existencias reales, el costo sale de las compras.
        await t.Http.PutAsJsonAsync($"/api/v1/inventory/items/{shrimp}", new { name = "Camarón", minStock = 0, referenceCost = 1 });
        Assert.Equal(32, (await Stock(t, shrimp)).GetProperty("averageCost").GetDecimal());
    }

    [Fact]
    public async Task El_inventario_es_de_cada_restaurante()
    {
        var a = await api.RegisterAsync();
        var b = await api.RegisterAsync();
        var shrimp = await Ingredient(a, "Camarón", 1000, 38000);
        Assert.Empty((await b.GetAsync("/inventory")).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await b.Http.GetAsync($"/api/v1/inventory/items/{shrimp}/movements")).StatusCode);
        await b.PostAsync("/inventory/waste", new { id = Guid.NewGuid(), itemId = shrimp, quantity = 1, reason = "x" }, HttpStatusCode.NotFound);
        await b.PostAsync("/inventory/purchases", new { id = Guid.NewGuid(), supplier = "x", lines = new[] { new { itemId = shrimp, quantity = 1, totalCost = 1 } } }, HttpStatusCode.NotFound);
        var dish = Id(Product(await b.GetAsync("/menu"), "Agua"));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Http.PutAsJsonAsync($"/api/v1/menu/products/{dish}/recipe",
            new { lines = new[] { new { itemId = shrimp, quantity = 1 } } })).StatusCode);
        Assert.Equal(1000, (await Stock(a, shrimp)).GetProperty("stock").GetDecimal());
    }

    [Fact]
    public async Task El_reporte_da_ganancia_por_plato_y_corta_el_mes_en_la_hora_del_restaurante()
    {
        var t = await api.RegisterAsync();
        var other = await api.RegisterAsync();
        await t.PostAsync("/cash/shifts", new { openingCash = 200000 }, HttpStatusCode.Created);
        decimal Value(JsonElement e, string name) => e.GetProperty(name).GetDecimal();

        // La primera mojarra se vende sin receta: su costo se estima luego con la receta actual.
        var uncosted = await ServedOrder(t);
        await t.PostAsync($"/orders/{uncosted}/payments", Pay(36000, tip: 3600), HttpStatusCode.OK);
        var fish = await Ingredient(t, "Mojarra", 10000, 135000);
        var dish = Id(Product(await t.GetAsync("/menu"), "Mojarra frita"));
        await SetRecipe(t, dish, (fish, 400)); // 5.400 por plato
        var costed = await ServedOrder(t, 1);
        await t.PostAsync($"/orders/{costed}/payments", Pay(36000), HttpStatusCode.OK);
        // Subir el costo después no cambia lo ya vendido.
        await t.PostAsync("/inventory/purchases", new { id = Guid.NewGuid(), supplier = "x",
            lines = new[] { new { itemId = fish, quantity = 9600, totalCost = 300000 } } }, HttpStatusCode.NoContent);
        // Una cuenta abierta todavía no es una venta.
        await ServedOrder(t, 2);

        // 31 de enero a las 10 p. m. en Bogotá ya es 1 de febrero en UTC.
        await using (var connection = new NpgsqlConnection(ApiFixture.AppConnection))
        {
            await connection.OpenAsync();
            await using var move = new NpgsqlCommand($"""
                SELECT set_config('app.tenant_id', (SELECT id::text FROM tenants WHERE slug = '{t.Slug}'), false);
                UPDATE orders SET closed_at = '2026-02-01T03:00:00Z' WHERE closed_at IS NOT NULL;
                """, connection);
            await move.ExecuteNonQueryAsync();
        }

        var january = await t.GetAsync("/reports/profit?year=2026&month=1");
        var totals = january.GetProperty("totals");
        // Guardado: 400 × 13,5 = 5.400. Estimado con el costo promedio de hoy: 400 × 22,375 = 8.950.
        Assert.Equal((2, 72000m, 72000m, 36000m, 14350m, 57650m), (totals.GetProperty("receipts").GetInt32(), Value(totals, "sales"),
            Value(totals, "costedSales"), Value(totals, "estimatedSales"), Value(totals, "cost"), Value(totals, "profit")));
        Assert.Equal(31, january.GetProperty("points").GetArrayLength());
        Assert.Equal(72000, Value(january.GetProperty("points")[30].GetProperty("totals"), "sales"));
        var product = Assert.Single(january.GetProperty("products").EnumerateArray());
        Assert.Equal((dish, 2, 57650m), (product.GetProperty("productId").GetString(),
            product.GetProperty("quantity").GetInt32(), Value(product, "profit")));
        Assert.Equal(0, Value((await t.GetAsync("/reports/profit?year=2026&month=2")).GetProperty("totals"), "sales"));

        var year = await t.GetAsync("/reports/profit?year=2026");
        Assert.Equal(12, year.GetProperty("points").GetArrayLength());
        Assert.Equal(57650, Value(year.GetProperty("points")[0].GetProperty("totals"), "profit"));

        // La merma y la devolución restan en el mes en que se registran, no en el de la venta.
        var item = (await Stock(t, fish)).GetProperty("averageCost").GetDecimal();
        await t.PostAsync("/inventory/waste", new { id = Guid.NewGuid(), itemId = fish, quantity = 100, reason = "Dañada" }, HttpStatusCode.NoContent);
        var payment = Id((await t.GetAsync($"/orders/{costed}")).GetProperty("payments")[0]);
        await t.PostAsync("/cash/refunds", new { id = Guid.NewGuid(), paymentId = payment, amount = 6000, reason = "Frío" }, HttpStatusCode.NoContent);
        var local = DateTime.UtcNow.AddHours(-5);
        var current = (await t.GetAsync($"/reports/profit?year={local.Year}&month={local.Month}")).GetProperty("totals");
        Assert.Equal((6000m, Math.Round(100 * item, 2)), (Value(current, "refunds"), Value(current, "waste")));
        Assert.Equal(-6000 - Math.Round(100 * item, 2), Value(current, "profit"));

        Assert.Equal(0, Value((await other.GetAsync("/reports/profit?year=2026")).GetProperty("totals"), "sales"));

        // Sin receta no hay con qué estimar: la venta queda fuera de la ganancia.
        await other.PostAsync("/cash/shifts", new { openingCash = 0 }, HttpStatusCode.Created);
        await other.PostAsync($"/orders/{await ServedOrder(other)}/payments", Pay(36000), HttpStatusCode.OK);
        var unknown = (await other.GetAsync($"/reports/profit?year={local.Year}&month={local.Month}")).GetProperty("totals");
        Assert.Equal((36000m, 0m, 0m, 0m), (Value(unknown, "sales"), Value(unknown, "costedSales"),
            Value(unknown, "estimatedSales"), Value(unknown, "profit")));
        Assert.Equal(HttpStatusCode.BadRequest, (await t.Http.GetAsync("/api/v1/reports/profit?year=2026&month=13")).StatusCode);
    }

    [Fact]
    public async Task Dos_personas_no_abren_la_misma_mesa()
    {
        var t = await api.RegisterAsync();
        var table = Id((await t.GetAsync("/floor"))[0].GetProperty("tables")[0]);
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            t.Http.PostAsJsonAsync("/api/v1/orders", new { tableId = table, guests = 2 })));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task El_mesero_no_administra_ni_toca_mesas_ajenas()
    {
        var t = await api.RegisterAsync();
        var orderOfAdmin = await OpenTable(t);
        await t.PostAsync("/users",
            new { name = "Laura", email = "laura@example.com", password = "clave-de-prueba", role = "Mesero" },
            HttpStatusCode.OK);
        var http = api.Factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Tenant-ID", t.Slug);
        var login = await http.PostAsJsonAsync("/api/v1/auth/login",
            new { email = "laura@example.com", password = "clave-de-prueba" });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/v1/kitchen/tickets?station=Cocina")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await http.PostAsync($"/api/v1/orders/{orderOfAdmin}/close", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/v1/cash/current")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/v1/inventory")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/v1/reports/profit?year=2026")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await http.PostAsJsonAsync($"/api/v1/orders/{orderOfAdmin}/payments", Pay(1))).StatusCode);
    }

    [Fact]
    public async Task El_refresh_token_rota_y_reutilizar_uno_viejo_cierra_la_sesion()
    {
        var t = await api.RegisterAsync();
        var http = api.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        http.DefaultRequestHeaders.Add("X-Tenant-ID", t.Slug);

        static string Cookie(HttpResponseMessage r) => r.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        async Task<HttpResponseMessage> Refresh(string cookie)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
            request.Headers.Add("Cookie", cookie);
            return await http.SendAsync(request);
        }

        var login = await http.PostAsJsonAsync("/api/v1/auth/login",
            new { email = "admin@example.com", password = "clave-de-prueba" });
        Assert.DoesNotContain("refresh", await login.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var first = Cookie(login);
        var rotated = await Refresh(first);
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(first)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(Cookie(rotated))).StatusCode);
    }

    [Fact]
    public async Task Los_datos_invalidos_responden_problem_details()
    {
        var response = await api.Factory.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new
        {
            restaurantName = "", slug = "A!", adminName = "", email = "x", password = "corta", loadSample = false
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("errors").TryGetProperty("slug", out _));
    }
}
