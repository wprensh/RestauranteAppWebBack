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
        await t.PostAsync($"/orders/{order}/close", null, HttpStatusCode.NoContent);
        Assert.Equal(JsonValueKind.Null,
            (await t.GetAsync("/floor"))[0].GetProperty("tables")[0].GetProperty("order").ValueKind);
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
