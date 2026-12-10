using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Automations.Api;
using Qep.Testing;
using static Modules.Automations.IntegrationTests.AutomationsApiHarness;

namespace Modules.Automations.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3: el purgador de Automations deja sin filas lo de la empresa que se elimina y no toca nada de la otra. Cada empresa
/// tiene un chatbot publicado en su número con un bloque HTTP contra su conexión «API externa» real, una plantilla guardada desde él, una
/// simulación, y una corrida de verdad (un entrante por el webhook y una pasada del motor) con su unidad y su llamada HTTP, contra la API
/// de mentira del proyecto.
/// </summary>
public sealed class AutomationsTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string HttpFlow(Guid connectionId) => $$"""
        { "schema": 1, "start": { "firstNodeId": "n1" }, "variables": [],
          "nodes": [
            { "id": "n1", "kind": "http", "title": "Buscar cliente", "connectionId": "{{connectionId}}", "method": "GET", "path": "/customers",
              "mapping": [ { "from": "data[0]", "to": "cliente" } ], "sampleResponse": { "data": [ { "id": 1 } ] },
              "outputs": { "ok": "n2", "error": "n3" } },
            { "id": "n2", "kind": "message", "title": "Encontrado", "text": "Cliente {cliente.id}", "outputs": { "next": "n4" } },
            { "id": "n3", "kind": "message", "title": "Falló", "text": "No pudimos buscarte.", "outputs": { "next": "n4" } },
            { "id": "n4", "kind": "resolve", "title": "Listo" }
          ] }
        """;

    [Fact]
    public async Task ThePurgeLeavesNoAutomationsRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        factory.ExternalApi.Respond(@"^/customers$", HttpStatusCode.OK, """{"data":[{"id":7}]}""");
        var tenant = await SeedAsync(factory, connectionString, "411", "412");
        var witness = await SeedAsync(factory, connectionString, "421", "422");
        using var scope = factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "automations");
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

    private static async Task<Guid> SeedAsync(QepApiFactory factory, string connectionString, string phoneNumberId, string wabaId)
    {
        var tenant = await RegisterTenantAsync(factory);
        await EnableAutomationsAsync(connectionString, tenant.TenantId);
        var whatsApp = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Servicio", phoneNumberId, wabaId);
        var api = await SeedExternalApiConnectionAsync(factory, tenant.TenantId, tenant.OwnerUserId, "API de clientes", "Active");
        var counter = 0;
        factory.MetaHandler.RespondWith($"/{phoneNumberId}/messages", _ => FakeMetaGraphHandler.Json(
            HttpStatusCode.OK,
            $$"""{"messaging_product":"whatsapp","messages":[{"id":"wamid.{{phoneNumberId}}.{{Interlocked.Increment(ref counter)}}"}]}"""));
        using var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        var chatbotId = await PublishChatbotAsync(client, tenant.TenantId, HttpFlow(api), whatsApp);
        var chatbots = $"{AutomationsUrl(tenant.TenantId)}/chatbots";

        var template = await client.PostAsJsonAsync(
            $"{chatbots}/{chatbotId}/save-as-template", new SaveAsTemplateRequest("Línea de servicio", "Support", "Busca al cliente."), Ct);
        Assert.Equal(HttpStatusCode.Created, template.StatusCode);
        var simulation = await client.PostAsJsonAsync($"{chatbots}/{chatbotId}/simulations", new StartSimulationRequest(false), Ct);
        Assert.Equal(HttpStatusCode.Created, simulation.StatusCode);

        // La corrida de verdad: un entrante por el webhook, la ingesta lo encola y el motor lo procesa.
        using (var anonymous = factory.CreateClient())
        {
            var response = await PostWebhookAsync(anonymous, InboundText(phoneNumberId, wabaId, $"5730{phoneNumberId}0001", "Hola"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await DrainDeliveriesAsync(factory);
        await DrainAutomationsAsync(factory);
        return tenant.TenantId;
    }

    /// <summary>Un entrante de texto con la forma literal de Meta, copia mínima de <c>MetaPayloads.InboundText</c> de Mensajería. También lo usa
    /// <c>AutomationsTenantDeletionIntakeTests</c>.</summary>
    internal static string InboundText(string phoneNumberId, string wabaId, string waId, string text)
    {
        var userId = "CO." + waId;
        var timestamp = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60).ToString(CultureInfo.InvariantCulture);
        return JsonSerializer.Serialize(new
        {
            @object = "whatsapp_business_account",
            entry = new[]
            {
                new
                {
                    id = wabaId,
                    changes = new[]
                    {
                        new
                        {
                            field = "messages",
                            value = new
                            {
                                messaging_product = "whatsapp",
                                metadata = new { display_phone_number = "15550000000", phone_number_id = phoneNumberId },
                                contacts = new[] { new { profile = new { name = "Laura" }, user_id = userId, wa_id = waId } },
                                messages = new[]
                                {
                                    new { from = waId, from_user_id = userId, id = $"wamid.in.{phoneNumberId}", timestamp, type = "text", text = new { body = text } },
                                },
                            },
                        },
                    },
                },
            },
        });
    }
}
