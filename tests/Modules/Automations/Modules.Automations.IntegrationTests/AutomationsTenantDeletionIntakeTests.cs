using System.Net;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Automations.IntegrationTests.AutomationsApiHarness;

namespace Modules.Automations.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.6 (Q3), criterio 2: un entrante que quedó en la cola del motor antes de que se pidiera la eliminación de la empresa
/// no arranca el bot, ni deja corridas, unidades ni mensajes. El host del pool no corre <c>IHostedService</c>, así que el worker de la
/// eliminación no la toma por detrás.
/// </summary>
public sealed class AutomationsTenantDeletionIntakeTests
{
    private const string PhoneNumberId = "431";
    private const string WabaId = "432";

    private const string Flow = """
        { "schema": 1, "start": { "firstNodeId": "n1" }, "variables": [],
          "nodes": [
            { "id": "n1", "kind": "message", "title": "Bienvenida", "text": "Hola, bienvenido a la línea de servicio.", "outputs": { "next": "n2" } },
            { "id": "n2", "kind": "resolve", "title": "Listo" }
          ] }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnInboundQueuedBeforeTheDeletionRunsNoBot()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableAutomationsAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Servicio", PhoneNumberId, WabaId);
        factory.MetaHandler.RespondWith($"/{PhoneNumberId}/messages", _ => FakeMetaGraphHandler.Json(
            HttpStatusCode.OK, """{"messaging_product":"whatsapp","messages":[{"id":"wamid.out.1"}]}"""));
        using (var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions))
        {
            await PublishChatbotAsync(client, tenant.TenantId, Flow, connectionId);
        }

        using (var anonymous = factory.CreateClient())
        {
            var response = await PostWebhookAsync(
                anonymous, AutomationsTenantDataPurgerTests.InboundText(PhoneNumberId, WabaId, $"5730{PhoneNumberId}0001", "Hola"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await DrainDeliveriesAsync(factory);
        Assert.Equal(1L, await CountAsync(
            connectionString, "SELECT count(*) FROM messaging.automation_inbox WHERE tenant_id = @t AND processed_at IS NULL", ("t", tenant.TenantId)));
        await RequestDeletionAsync(factory, tenant.TenantId);
        var before = await FingerprintAsync(factory, connectionString, tenant.TenantId);

        await DrainAutomationsAsync(factory);

        // El reclamo de la cola suma su intento y su lease (es como la cola suelta un trabajo); la fila sigue sin procesar.
        Assert.Equal(
            ["messaging.automation_inbox.tenant_id"],
            TenantDataPurgerRows.Changed(before, await FingerprintAsync(factory, connectionString, tenant.TenantId)));
        Assert.Equal(1L, await CountAsync(
            connectionString,
            "SELECT count(*) FROM messaging.automation_inbox WHERE tenant_id = @t AND processed_at IS NULL AND outcome IS NULL",
            ("t", tenant.TenantId)));
        Assert.Equal(0L, await CountAsync(
            connectionString, "SELECT count(*) FROM automations.conversation_runs WHERE tenant_id = @t", ("t", tenant.TenantId)));
        Assert.Equal(0L, await CountAsync(
            connectionString, "SELECT count(*) FROM automations.run_units WHERE tenant_id = @t", ("t", tenant.TenantId)));
        Assert.DoesNotContain(
            factory.MetaHandler.Requests,
            request => request.Uri?.AbsolutePath.EndsWith($"/{PhoneNumberId}/messages", StringComparison.Ordinal) == true
                && !IsReadReceipt(request.Body));
    }

    /// <summary>La eliminación pedida por el agregado y la unidad de trabajo de Tenancy del host.</summary>
    private static async Task RequestDeletionAsync(QepApiFactory factory, Guid tenantId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantDeletionRepository>().Add(TenantDeletion.Request(
            new TenantId(tenantId), "empresa-eliminada", "Empresa eliminada", null, Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        await scope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);
    }

    /// <summary>Las filas de la empresa en todas las columnas de todos los purgadores del host.</summary>
    private static async Task<Dictionary<string, string>> FingerprintAsync(QepApiFactory factory, string connectionString, Guid tenantId)
    {
        using var scope = factory.Services.CreateScope();
        return await TenantDataPurgerRows.FingerprintAsync(
            connectionString, scope.ServiceProvider.GetServices<ITenantDataPurger>(), tenantId);
    }
}
