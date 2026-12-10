using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.ServiceContracts.Application;
using Modules.Tenancy.Application;
using Qep.Testing;
using static Modules.ServiceContracts.IntegrationTests.ServiceContractsApiHarness;

namespace Modules.ServiceContracts.IntegrationTests;

/// <summary>
/// Spec 2026-12-10 §2.3 (rebanada 4, tarea 3): el purgador de contratos de servicio (esquema <c>billing</c>) deja sin filas lo de la
/// empresa que se elimina y no toca nada de la otra. Cada empresa tiene, por la API y la corrida diaria: ajustes, el perfil de cobro
/// de un cliente, un servicio con su primer cobro (vence hoy), un cambio de precio y un reajuste programado, el IPC de un año, y lo
/// que la corrida escribe al avisar ese cobro: el mensaje al cliente con su paso de recordatorio, el resumen del encargado y la corrida.
/// </summary>
public sealed class ServiceContractsTenantDataPurgerTests
{
    // 09:00 en America/Bogota, una hora después de SendHourLocal = 8: la corrida del día sí corre.
    private static readonly DateTimeOffset NineLocal = new(2026, 3, 10, 14, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoBillingRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString, services =>
        {
            services.RemoveAll<ITenantClock>();
            services.AddSingleton<ITenantClock>(new FixedTenantClock(NineLocal));
            // El borde de WhatsApp: los ajustes sólo guardan una conexión que el directorio lista.
            services.RemoveAll<IServiceContractsWhatsAppOutbound>();
            services.AddSingleton<IServiceContractsWhatsAppOutbound>(new ListedConnection());
        });
        var tenant = Guid.Parse(TenantId);
        var witness = Guid.Parse(OtherTenantId);
        await SeedAsync(factory, TenantId);
        await SeedAsync(factory, OtherTenantId);
        using var scope = factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "service_contracts");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));

        var purged = await purger.PurgeAsync(tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness));
        Assert.Equal(0, await purger.PurgeAsync(tenant, Ct));
    }

    private static async Task SeedAsync(QepApiFactory factory, string tenantId)
    {
        await SeedTenantAsync(factory, tenantId);
        using var manager = CreateClient(
            factory, SubjectId, tenantId, ServiceContractsPermissions.Read, ServiceContractsPermissions.Manage);
        var url = ServiceContractsUrl(tenantId);
        var admin = await SeedMemberAsync(factory, $"ana-{Guid.NewGuid():N}@example.com", "Ana Admin", "admin", tenantId: tenantId);
        var customerId = await SeedCustomerAsync(factory, Guid.Parse(tenantId), "Panadería La Esquina", "+573001234567", "pan@example.com");

        await OkAsync(await manager.PutAsJsonAsync($"{url}/settings", new { whatsAppConnectionId = ListedConnection.Id }, Ct));
        await OkAsync(await manager.PutAsJsonAsync($"{url}/ipc-rates/2025", new { rate = 5.2m, expectedRate = (decimal?)null }, Ct));

        // El servicio nace con su perfil y su primer cobro, que vence hoy.
        var created = await manager.PostAsJsonAsync(
            $"{url}/services",
            new
            {
                customerId,
                name = "Hosting",
                price = 150000m,
                currency = (string?)null,
                cycle = "Monthly",
                firstDueDate = "2026-03-10",
                profile = new { channel = "Email", assigneeMemberId = admin },
                description = (string?)null,
            },
            Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await BodyAsync(created));
        var serviceId = (await JsonOfAsync(created)).GetProperty("service").GetProperty("id").GetGuid();
        var serviceUrl = $"{url}/services/{serviceId}";

        var edited = await OkAsync(await manager.SendAsync(
            WithVersion(HttpMethod.Put, serviceUrl, 1, new { name = "Hosting", price = 160000m, currency = "COP", priceChangeReason = "Más usuarios" }),
            Ct));
        await OkAsync(await manager.SendAsync(
            WithVersion(
                HttpMethod.Post,
                $"{serviceUrl}/price-schedule",
                edited.GetProperty("service").GetProperty("version").GetInt64(),
                new { newPrice = 170000m, reason = "Reajuste pactado" }),
            Ct));

        // La corrida avisa el cobro de hoy: mensaje al cliente, su paso, el resumen del encargado y la corrida misma.
        await using var running = factory.Services.CreateAsyncScope();
        await running.ServiceProvider.GetRequiredService<IServiceContractsReminderProcessor>().ProcessTenantAsync(Guid.Parse(tenantId), Ct);
    }

    private static HttpRequestMessage WithVersion(HttpMethod method, string url, long version, object body) =>
        new(method, url)
        {
            Headers = { { "If-Match", $"\"{version}\"" } },
            Content = JsonContent.Create(body),
        };

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    /// <summary>Una conexión de WhatsApp lista; el aviso de la prueba sale por correo, así que nunca se envía por aquí.</summary>
    private sealed class ListedConnection : IServiceContractsWhatsAppOutbound
    {
        public static readonly Guid Id = Guid.Parse("01900000-0000-7000-8000-0000000000c1");

        public Task<ServiceContractsSendResult> SendAsync(
            ServiceContractsWhatsAppContext context, ServiceContractsCustomerMessage message, Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<ServiceContractsSendResult>(new ServiceContractsSendResult.Failed("channel_not_configured"));

        public Task<IReadOnlyList<ServiceContractsConnectionDto>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ServiceContractsConnectionDto>>([new(Id, "Línea principal", "+573001112233", true, null)]);
    }

    /// <summary>El reloj del tenant quieto en un instante: la «hoy» de la API y de la corrida es la misma.</summary>
    private sealed class FixedTenantClock(DateTimeOffset utcNow) : ITenantClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;

        public Task<TenantCalendar> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new TenantCalendar(UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")));
    }
}
