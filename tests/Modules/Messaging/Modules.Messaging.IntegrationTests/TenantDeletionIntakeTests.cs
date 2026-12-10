using System.Diagnostics.Metrics;
using System.Net;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.5 y §2.6, criterio 2: un webhook de Meta o un trabajo en cola de una empresa con la eliminación pedida
/// (<c>Running</c>) o terminada (<c>Completed</c>) no escribe ninguna fila de esa empresa, en ningún módulo, ni siquiera con la ruta
/// todavía en la caché de 60 s. La eliminación entra por el agregado <c>TenantDeletion</c>, y el host no corre el worker de la
/// eliminación: la tomaría por detrás y purgaría lo que la prueba compara.
/// </summary>
public sealed class TenantDeletionIntakeTests
{
    private const string PhoneNumberId = "111";
    private const string WabaId = "222";
    private const string FirstWaId = "573001110001";

    private const string Listing = """
        {"data":[{"id":"1407","name":"promo","language":"es","status":"PENDING","category":"MARKETING","parameter_format":"POSITIONAL",
                  "components":[{"type":"BODY","text":"Hola {{1}}"}]}]}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static long NowSeconds => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    [Fact]
    public async Task AWhatsAppInboundOfATenantBeingDeletedCreatesNoRow()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        await RequestDeletionAsync(f.Host, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await PostAndDrainAsync(f, MetaPayloads.InboundText(PhoneNumberId, "573001110002", "wamid.2", NowSeconds, "hola"));

        Assert.Equal(2L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.webhook_deliveries WHERE processed_at IS NOT NULL"));
        Assert.Equal(0L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t AND wa_id = '573001110002'", ("t", f.TenantId)));
        Assert.Equal(0L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM customers.customers WHERE tenant_id = @t AND phone_e164 = '+573001110002'", ("t", f.TenantId)));
        Assert.Equal(1L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM messaging.automation_inbox WHERE tenant_id = @t", ("t", f.TenantId)));
        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Contains((1L, "whatsapp", "tenant_deleted"), f.Recorder.Measurements);
    }

    /// <summary>Hoy los estados, el historial, los ecos, los contactos y los cambios de usuario se aplican aunque la conexión esté
    /// pausada o el módulo apagado; con la eliminación pedida, ninguno escribe. La huella compara cada fila, no sólo el conteo: un
    /// estado o una cuenta deshabilitada actualizan sin insertar.</summary>
    [Theory]
    [InlineData("status")]
    [InlineData("history")]
    [InlineData("echo")]
    [InlineData("contacts")]
    [InlineData("user_id_update")]
    [InlineData("account_update")]
    [InlineData("template_status")]
    public async Task EveryWhatsAppChangeOfATenantBeingDeletedWritesNothing(string change)
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        var payload = await PrepareChangeAsync(f, change);
        await RequestDeletionAsync(f.Host, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await PostAndDrainAsync(f, payload);

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Contains(f.Recorder.Measurements, measurement => measurement is { Provider: "whatsapp", Reason: "tenant_deleted" });
    }

    [Fact]
    public async Task AnInstagramInboundOfATenantBeingDeletedCreatesNoRow()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var f = await ArrangeAsync(connectionString);
        await SeedInstagramConnectionAsync(f.Host, f.TenantId, "Instagram Ventas", InstagramPayloads.DefaultAccountId);
        f.Factory.MetaHandler.Respond(@"^/v24\.0/\d+\?", HttpStatusCode.OK, """{"name":"Laura Pérez","username":"laura.perez","id":"1"}""");
        await PostInstagramAndDrainAsync(f, InstagramPayloads.Text("m1", NowSeconds, "hola"));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId)));
        await RequestDeletionAsync(f.Host, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await PostInstagramAndDrainAsync(f, InstagramPayloads.Text("m2", NowSeconds, "hola", userId: "6543210987654321"));

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId)));
        Assert.Equal(2L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.webhook_deliveries WHERE processed_at IS NOT NULL"));
        Assert.Contains((1L, "instagram", "tenant_deleted"), f.Recorder.Measurements);
    }

    /// <summary>La ruta sigue en la caché de <c>WebhookRouting</c> hasta 60 s después de que el purgador de Integrations borró la
    /// conexión: sin la guarda, el entrante abriría otra vez la conversación de una empresa que ya no existe.</summary>
    [Fact]
    public async Task AWebhookAfterTheDeletionCompletedCreatesNoRow()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        using (var scope = f.Host.Services.CreateScope())
        {
            foreach (var purger in scope.ServiceProvider.GetServices<ITenantDataPurger>()
                .Where(purger => purger.Source is "integrations" or "messaging"))
            {
                await purger.PurgeAsync(f.TenantId, Ct);
            }
        }

        await RequestDeletionAsync(f.Host, f.TenantId, completed: true);
        var before = await FingerprintAsync(f, f.TenantId);

        await PostAndDrainAsync(f, MetaPayloads.InboundText(PhoneNumberId, FirstWaId, "wamid.after", NowSeconds, "¿siguen ahí?"));

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId)));
        Assert.Contains((1L, "whatsapp", "tenant_deleted"), f.Recorder.Measurements);
    }

    /// <summary>El host propio de cada prueba. <c>Host</c> es la fábrica sin el worker de la eliminación: todo request y todo worker van
    /// por él.</summary>
    private sealed record Fixture(
        QepApiFactory Factory, WebApplicationFactory<Program> Host, string ConnectionString, RegisteredTenant Tenant,
        WebhookDiscardRecorder Recorder) : IDisposable
    {
        public Guid TenantId => Tenant.TenantId;

        public Guid ConnectionId { get; init; }

        public void Dispose()
        {
            Recorder.Dispose();
            Factory.Dispose();
        }
    }

    /// <summary>Una empresa con Messaging y la cola del motor prendida, sin conexión.</summary>
    private static async Task<Fixture> ArrangeAsync(string connectionString)
    {
        var factory = new QepApiFactory(connectionString, enqueueAutomation: true);
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var workers = services
                .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType?.Name == "TenantDeletionWorker")
                .ToList();
            Assert.Single(workers);
            foreach (var descriptor in workers)
            {
                services.Remove(descriptor);
            }
        }));
        var tenant = await RegisterTenantAsync(host);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        return new Fixture(factory, host, connectionString, tenant, new WebhookDiscardRecorder(host.Services.GetRequiredService<IMeterFactory>()));
    }

    /// <summary>La conexión de WhatsApp ocupada por un bot (así la ingesta encola en <c>automation_inbox</c>, como
    /// <c>AutomationInboxTests</c>) y un primer entrante, aceptado, que deja la ruta en la caché de 60 s.</summary>
    private static async Task<Fixture> ArrangeWhatsAppAsync(string connectionString)
    {
        var f = await ArrangeAsync(connectionString);
        var connectionId = await SeedWhatsAppConnectionAsync(f.Host, f.TenantId, "Ventas", PhoneNumberId, WabaId);
        await ExecuteAsync(
            connectionString,
            "INSERT INTO messaging.connection_bots (connection_id, tenant_id, bot_kind, bot_id, bot_name, reserved_at) VALUES (@c, @t, 1, gen_random_uuid(), 'Bot', now())",
            ("c", connectionId), ("t", f.TenantId));
        f = f with { ConnectionId = connectionId };
        await PostAndDrainAsync(f, MetaPayloads.InboundText(PhoneNumberId, FirstWaId, "wamid.1", NowSeconds - 60, "hola"));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId)));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.automation_inbox WHERE tenant_id = @t", ("t", f.TenantId)));
        return f;
    }

    /// <summary>Lo que cada cambio necesita para escribir algo si la guarda faltara, y su cuerpo.</summary>
    private static async Task<string> PrepareChangeAsync(Fixture f, string change)
    {
        var now = NowSeconds;
        switch (change)
        {
            case "status":
                var conversationId = await ScalarAsync<Guid>(f.ConnectionString,
                    "SELECT id FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId));
                await SeedOutboundAsync(f.ConnectionString, conversationId, f.TenantId, f.ConnectionId, "wamid.out", occurredAtUnix: now - 30);
                return MetaPayloads.Status(PhoneNumberId, "wamid.out", "delivered", now);
            case "history":
                return MetaPayloads.History(PhoneNumberId, 0, 1, 100, ("573001110003", [("wamid.h1", "hola", now - 600, false)]));
            case "echo":
                return MetaPayloads.SmbEchoes(PhoneNumberId, "573001110004", "wamid.e1", "te escribo desde la app", now);
            case "contacts":
                return MetaPayloads.ContactsSync(PhoneNumberId, "+573001110005", "Ana Pérez", "Ana");
            case "user_id_update":
                return MetaPayloads.UserIdUpdate(MetaPayloads.UserIdFor(FirstWaId), "CO.9999999999999999", PhoneNumberId, WabaId);
            case "account_update":
                return MetaPayloads.AccountUpdate(WabaId, "DISABLED_UPDATE", "DISABLE");
            case "template_status":
                f.Factory.MetaHandler.Respond($"/{WabaId}/message_templates", HttpStatusCode.OK, Listing);
                using (var admin = CreateClient(f.Host, f.Tenant.OwnerUserId, f.TenantId, TemplatePermissions))
                {
                    Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(TemplateManagementUrl(f.TenantId, f.ConnectionId), Ct)).StatusCode);
                }

                Assert.Equal(1L, await CountAsync(f.ConnectionString,
                    "SELECT count(*) FROM messaging.message_templates WHERE tenant_id = @t", ("t", f.TenantId)));
                return MetaPayloads.TemplateStatusUpdate(WabaId, 1407L, "promo", "es", "APPROVED", "NONE");
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }
    }

    private static async Task PostAndDrainAsync(Fixture f, string body)
    {
        using var anonymous = f.Host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(anonymous, body)).StatusCode);
        await DrainDeliveriesAsync(f.Host);
    }

    private static async Task PostInstagramAndDrainAsync(Fixture f, string body)
    {
        using var anonymous = f.Host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await PostInstagramWebhookAsync(anonymous, body)).StatusCode);
        await DrainDeliveriesAsync(f.Host);
    }

    /// <summary>La eliminación pedida por el agregado y la unidad de trabajo de Tenancy del host; con <paramref name="completed"/>,
    /// ya terminada.</summary>
    private static async Task RequestDeletionAsync(WebApplicationFactory<Program> host, Guid tenantId, bool completed = false)
    {
        using var scope = host.Services.CreateScope();
        var deletion = TenantDeletion.Request(
            new TenantId(tenantId), "empresa-eliminada", "Empresa eliminada", null, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        if (completed)
        {
            deletion.Complete(DateTimeOffset.UtcNow, new Dictionary<string, int>());
        }

        scope.ServiceProvider.GetRequiredService<ITenantDeletionRepository>().Add(deletion);
        await scope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);
    }

    /// <summary>Las filas de la empresa en todas las columnas de todos los purgadores del host (<see cref="TenantDataPurgerRows"/>).</summary>
    private static async Task<Dictionary<string, string>> FingerprintAsync(Fixture f, Guid tenantId)
    {
        using var scope = f.Host.Services.CreateScope();
        return await TenantDataPurgerRows.FingerprintAsync(
            f.ConnectionString, scope.ServiceProvider.GetServices<ITenantDataPurger>(), tenantId);
    }
}
