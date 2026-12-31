using System.Net;
using System.Net.Http.Json;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Testcontainers.PostgreSql;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantScene;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// El salón de <see cref="RestaurantScene"/> listo para cobrar: una empresa, un cajero (el dueño) y dos hamburguesas y una limonada
/// entregadas, 43.000 en total. <see cref="SessionId"/> es su caja abierta, o vacío si la escena se armó sin caja.
/// </summary>
internal sealed record RestaurantChargeScene(RestaurantScene Scene, HttpClient Cashier, Guid SessionId)
{
    public const decimal Total = 43_000m;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public Guid TenantId => Scene.TenantId;

    public Guid CheckId => Scene.CheckId;

    public string Url => Scene.Url;

    public string PosUrl => PosApiHarness.PosUrl(TenantId);

    public static async Task<RestaurantChargeScene> ArrangeChargeAsync(
        QepApiFactory factory, PostgreSqlContainer database, bool openRegister = true)
    {
        var scene = await ArrangeSceneAsync(factory, database);
        var tenant = scene.Restaurant.Tenant;
        await CreateCompanyAsync(tenant.Seeder, tenant.TenantId);
        var cashier = CreateClient(
            factory, tenant.OwnerUserId, tenant.TenantId,
            [.. AdminPosPermissions, .. RestaurantTenant.ManagerPermissions]);
        var sessionId = openRegister ? await OpenRegisterAsync(cashier, tenant.TenantId) : Guid.Empty;
        var sent = await DetailAsync(
            await SendAsync(
                scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(), Item(scene.BurgerId, 2m),
                Item(scene.LemonadeId)),
            HttpStatusCode.Created);
        foreach (var item in sent.Rounds.SelectMany(round => round.Items))
        {
            var served = await scene.Manager.PostAsync($"{scene.Url}/items/{item.Id}/served", content: null, Ct);
            Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        }

        return new RestaurantChargeScene(scene, cashier, sessionId);
    }

    public static async Task<Guid> OpenRegisterAsync(HttpClient cashier, Guid tenantId)
    {
        var response = await cashier.PostAsJsonAsync(
            $"{PosApiHarness.PosUrl(tenantId)}/sessions", new { companyId = (Guid?)null, openingFloat = 100_000m }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<PosOpenSessionResponse>(Ct);
        return session!.Id;
    }

    /// <summary>Cobro en efectivo de 43.000 más 4.300 de propina, con un billete de 50.000.</summary>
    public object Body(
        Guid id, decimal tip = 4_300m, object[]? payments = null, decimal total = Total, object[]? items = null,
        Guid? sessionId = null) =>
        new
        {
            id,
            cashSessionId = sessionId ?? (SessionId == Guid.Empty ? Guid.CreateVersion7() : SessionId),
            expectedTotal = total,
            tipAmount = tip,
            payments = payments ?? [new { method = "Cash", tendered = 50_000m }],
            items,
        };

    /// <summary>Cobro con tarjeta y sin propina de lo elegido (spec 913); sin <paramref name="items"/>, de lo que falta.</summary>
    public object CardBody(Guid id, decimal total, object[]? items = null, Guid? sessionId = null) =>
        Body(id, tip: 0m, payments: [new { method = "Card", amount = total }], total: total, items: items, sessionId: sessionId);

    /// <summary>Un plato de la cuenta y cuánto de él; el 0 son las dos hamburguesas y el 1 la limonada.</summary>
    public async Task<object> ItemAsync(int position, decimal quantity) =>
        new { itemId = (await CheckAsync()).Rounds[0].Items[position].Id, quantity };

    /// <summary>Otro cajero del tenant con su caja abierta.</summary>
    public async Task<(HttpClient Client, Guid SessionId)> SecondCashierAsync(
        QepApiFactory factory, PostgreSqlContainer database)
    {
        var invited = await InviteCashierAsync(factory, database, Scene.Restaurant.Tenant, [.. AdminPosPermissions]);
        return (invited.Client, await OpenRegisterAsync(invited.Client, TenantId));
    }

    public Task<HttpResponseMessage> ChargeAsync(Guid id) => ChargeAsync(Cashier, Body(id));

    public Task<HttpResponseMessage> ChargeAsync(HttpClient client, object body, Guid? checkId = null) =>
        client.PostAsJsonAsync($"{Url}/checks/{checkId ?? CheckId}/charge", body, Ct);

    public static async Task<PosSaleResponse> SaleAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{response.StatusCode}: {text}");
        var sale = await response.Content.ReadFromJsonAsync<PosSaleResponse>(Ct);
        Assert.NotNull(sale);
        return sale;
    }

    public async Task<RegisterContextResponse> RegisterAsync()
    {
        var register = await Cashier.GetFromJsonAsync<RegisterContextResponse>($"{PosUrl}/register", Ct);
        Assert.NotNull(register);
        return register;
    }

    public async Task<TableCheckDetailDto> CheckAsync() =>
        await DetailAsync(await Scene.Manager.GetAsync($"{Url}/checks/{CheckId}", Ct), HttpStatusCode.OK);
}
